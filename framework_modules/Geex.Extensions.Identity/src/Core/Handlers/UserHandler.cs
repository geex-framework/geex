using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using MediatX;

using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Identity.Core.Handlers
{
    public class UserHandler :
        IRequestHandler<CreateUserRequest, IUser>,
        IRequestHandler<DeleteUserRequest, bool>,
        IRequestHandler<AssignRoleRequest, bool>,
        IRequestHandler<AssignOrgRequest, bool>,
        IRequestHandler<ChangeOrganizationMembersRequest, bool>,
        IRequestHandler<TransferOrganizationMembersRequest, bool>,
        IRequestHandler<ImportUsersRequest, UserImportResult>,
        IRequestHandler<EditUserRequest, IUser>,
        IRequestHandler<ResetUserPasswordRequest, IUser>,
        IRequestHandler<ChangePasswordRequest, IUser>,
        IEventHandler<UserOrgChangedEvent>,
        ICommonHandler<IUser, User>
    {
        public IUnitOfWork Uow { get; }
        private ICurrentUser Actor => Uow.ServiceProvider.GetRequiredService<ICurrentUser>();
        private UserChangeHistory History => Uow.ServiceProvider.GetRequiredService<UserChangeHistory>();

        public UserHandler(IUnitOfWork uow) => Uow = uow;

        /// <summary>pims 旧删除契约：按 Id 删除用户（与 V11 DeleteUser(targets) 的复核删除共用实体删除链）。</summary>
        public async Task<bool> Handle(DeleteUserRequest request, CancellationToken cancellationToken)
        {
            var user = Uow.Query<IUser>().GetById(request.Id);
            await user.DeleteAsync();
            return true;
        }

        /// <summary>pims 旧创建契约：直接转调 V11 Uow.Create 创建链（实体初始化/角色组织分配/停用计划均在其中完成）。
        /// 显式 Attach（幂等）保证创建后即在工作单元跟踪缓存中，供 init_admin 等先创建后分配场景使用。</summary>
        public virtual Task<IUser> Handle(CreateUserRequest request, CancellationToken cancellationToken)
        {
            var user = Uow.Create(request);
            Uow.Attach(user);
            return Task.FromResult<IUser>(user);
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual Task<bool> Handle(AssignRoleRequest request, CancellationToken cancellationToken)
        {
            if (Uow.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true && request.UserIds is { Count: > 0 })
            {
                var legacyUsers = Uow.Query<User>().Where(x => request.UserIds.Contains(x.Id)).ToList();
                var legacyRoles = Uow.Query<Role>().Where(x => request.Roles.Contains(x.Id)).ToList()
                    .Select(role => new RevisionTarget(role.Id, role.Revision)).ToList();
                foreach (var user in legacyUsers)
                {
                    var before = History.Capture(user);
                    user.ApplyValidatedRoles(legacyRoles);
                    History.Record(user, before, "角色分配");
                }
                return Task.FromResult(true);
            }
            var targetList = request.Targets;
            var users = ReviewedUsers(targetList);
            var roles = Uow.RequireRoles(users.MemberTenant(), request.Roles);
            foreach (var user in users)
            {
                var before = History.Capture(user);
                user.ApplyValidatedRoles(roles);
                History.Record(user, before, "角色分配");
            }
            return Task.FromResult(true);
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual Task<IUser> Handle(EditUserRequest request, CancellationToken cancellationToken)
            => Uow.EditVisibleUserAsync(Actor, request, cancellationToken);

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual Task<bool> Handle(AssignOrgRequest request, CancellationToken cancellationToken)
        {
            var targets = request.UserOrgsMap.Select(x => new RevisionTarget(x.UserId, x.Revision)).ToList();
            if (targets.DistinctBy(x => x.Id).Count() != targets.Count)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "每名用户只能提交一份组织清单.");
            var users = ReviewedUsers(targets).ToDictionary(x => x.Id);
            var references = request.UserOrgsMap.ToDictionary(x => x.UserId, x => x.Organizations);
            foreach (var group in request.UserOrgsMap.Where(x => x.Organizations == null).GroupBy(x => users[x.UserId].TenantCode ?? ""))
            {
                if (group.Any(x => x.OrgCodes == null))
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择有效组织.");
                var organizationsByCode = Uow.RequireOrganizations(group.Key, group.SelectMany(x => x.OrgCodes!)).ToDictionary(x => x.Code);
                foreach (var item in group)
                    references[item.UserId] = item.OrgCodes!.Select(code => new OrganizationReference(organizationsByCode[code].Id, code)).ToList();
            }
            var organizations = request.UserOrgsMap.GroupBy(x => users[x.UserId].TenantCode ?? "")
                .SelectMany(group => Uow.RequireSelectedOrganizations(group.Key, group.SelectMany(x => references[x.UserId]!)))
                .ToDictionary(org => org.Id);

            foreach (var item in request.UserOrgsMap)
            {
                var user = users[item.UserId];
                var before = History.Capture(user);
                user.ApplyValidatedOrgs(references[item.UserId]!.DistinctBy(org => org.Id).Select(org => organizations[org.Id]).ToList());
                History.Record(user, before, "组织分配");
            }
            return Task.FromResult(true);
        }

        private List<User> ReviewedUsers(List<RevisionTarget> targets)
        {
            if (targets is not { Count: > 0 } || targets.Any(x => string.IsNullOrWhiteSpace(x?.Id)))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择成员.");
            var ids = targets.Select(x => x.Id).Distinct().ToArray();
            var users = Uow.VisibleUsers(Actor).Where(x => ids.Contains(x.Id)).ToList();
            // pims 兼容：旧 UserIds 调用无快照版本时以当前版本补齐（提交期仍有乐观锁）。
            var reviewed = users.Select(user => new RevisionTarget(user.Id,
                targets.FirstOrDefault(t => t.Id == user.Id && !string.IsNullOrWhiteSpace(t.Revision))?.Revision
                    ?? user.Revision ?? "")).ToList();
            users.RequireRevisions(reviewed);
            return users;
        }

        public Task<bool> Handle(ChangeOrganizationMembersRequest request, CancellationToken cancellationToken)
        {
            if (request.Organization == null && !string.IsNullOrWhiteSpace(request.OrgCode) &&
                Uow.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true)
            {
                var legacyIds = request.UserIds.Distinct().ToList();
                if (legacyIds.Count == 0 || legacyIds.Count > 200 || !Uow.Query<IOrg>().Any(x => x.Code == request.OrgCode))
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择有效组织及 1-200 名用户.");
                var legacyUsers = Uow.Query<User>().Where(x => legacyIds.Contains(x.Id)).ToList();
                if (legacyUsers.Count != legacyIds.Count)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分用户不存在或不可访问, 请刷新后重试.");
                foreach (var user in legacyUsers)
                {
                    var before = History.Capture(user);
                    var next = request.Add ? user.OrgCodes.Append(request.OrgCode).Distinct().ToList()
                        : user.OrgCodes.Where(x => x != request.OrgCode).ToList();
                    if (user.OrgCodes.SequenceEqual(next)) continue;
                    user.ApplyLegacyOrgCodes(next);
                    History.Record(user, before, request.Add ? "添加组织成员" : "移出组织成员");
                }
                return Task.FromResult(true);
            }
            var ids = request.UserIds?.Distinct().ToList();
            if (ids is not { Count: > 0 and <= 200 } || request.Organization == null)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择有效组织及 1-200 名用户.");
            var users = Uow.VisibleUsers(Actor).Where(x => ids.Contains(x.Id)).ToList();
            if (users.Count != ids.Count)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分用户不存在或不可访问, 请刷新后重试.");
            var org = Uow.RequireSelectedOrganizations(users.MemberTenant(), [request.Organization]).Single();
            var code = org.Code;
            foreach (var user in users)
            {
                var before = History.Capture(user);
                var next = request.Add ? user.OrgCodes.Append(code).Distinct().ToList()
                    : user.OrgCodes.Where(x => x != code).ToList();
                if (user.OrgCodes.SequenceEqual(next)) continue;
                user.ApplyValidatedOrgs(next, org);
                History.Record(user, before, request.Add ? "添加组织成员" : "移出组织成员");
            }
            return Task.FromResult(true);
        }

        public Task<bool> Handle(TransferOrganizationMembersRequest request, CancellationToken cancellationToken)
        {
            if (!Uow.DbContext.TryEnsureTransaction())
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "转移组织成员需要数据库支持事务.");
            Uow.DbContext.RequireDomainEventSuccess = true;
            if (request.Members is not { Count: > 0 } && request.UserIds is { Count: > 0 } &&
                Uow.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true)
            {
                var ids = request.UserIds.Distinct().ToList();
                if (ids.Count == 0 || ids.Count > 200 || string.IsNullOrWhiteSpace(request.SourceOrgCode)
                    || string.IsNullOrWhiteSpace(request.TargetOrgCode) || request.SourceOrgCode == request.TargetOrgCode)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择不同的来源和目标组织及 1-200 名用户.");
                var orgs = Uow.Query<Org>().Where(x => x.Code == request.SourceOrgCode || x.Code == request.TargetOrgCode).ToList();
                var source = orgs.Where(x => x.Code == request.SourceOrgCode).ToList();
                var target = orgs.Where(x => x.Code == request.TargetOrgCode).ToList();
                if (source.Count != 1 || target.Count != 1 || source[0].TenantCode != target[0].TenantCode)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "组织不存在或不可访问, 请刷新后重试.");
                var users = Uow.Query<User>().Where(x => ids.Contains(x.Id)).ToList();
                if (users.Count != ids.Count || users.Any(x => x.TenantCode != source[0].TenantCode || !x.OrgCodes.Contains(request.SourceOrgCode)))
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "所选成员已发生变化或不可访问, 请刷新后重试.");
                foreach (var user in users)
                {
                    var before = History.Capture(user);
                    user.ApplyLegacyOrgCodes(user.OrgCodes.Where(x => x != request.SourceOrgCode).Append(request.TargetOrgCode).Distinct().ToList());
                    History.Record(user, before, "转移组织成员");
                }
                return Task.FromResult(true);
            }
            foreach (var (user, transfer, target) in PrepareTransfer(Uow, request))
            {
                var before = History.Capture(user);
                user.ApplyValidatedOrgs(transfer.After, target);
                History.Record(user, before, "转移组织成员");
            }
            return Task.FromResult(true);
        }

        internal static IEnumerable<(User User, OrganizationMemberTransfer Transfer, Org Target)> PrepareTransfer(
            IUnitOfWork uow, OrganizationTransferScope request)
        {
            IEnumerable<string> selected = request switch
            {
                PreviewOrganizationMemberTransferRequest preview => preview.UserIds,
                TransferOrganizationMembersRequest confirmation when confirmation.Members is { Count: > 0 } => confirmation.Members.Select(x => x.Id),
                TransferOrganizationMembersRequest => throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择成员."),
                _ => throw new ArgumentOutOfRangeException(nameof(request))
            };
            var ids = selected.Distinct().ToList();
            if (ids.Count == 0 || ids.Count > 200 || string.IsNullOrWhiteSpace(request.SourceOrgCode)
                || string.IsNullOrWhiteSpace(request.TargetOrgCode) || request.SourceOrgCode == request.TargetOrgCode)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择不同的来源和目标组织及 1-200 名用户.");
            var users = uow.VisibleUsers(uow.ServiceProvider.GetRequiredService<ICurrentUser>()).Where(x => ids.Contains(x.Id)).ToList();
            if (users.Count != ids.Count || users.Any(x => !x.OrgCodes.Contains(request.SourceOrgCode)))
                throw new WriteConflictException(WriteConflictReason.SelectionChanged, "所选成员已发生变化或不可访问, 请刷新后重试.");
            if (request is TransferOrganizationMembersRequest transfer) users.RequireRevisions(transfer.Members);
            var organizations = uow.RequireSelectedOrganizations(users.MemberTenant(),
                [new(request.SourceOrgId, request.SourceOrgCode), new(request.TargetOrgId, request.TargetOrgCode)],
                OrganizationSelection.Transfer);
            var target = organizations.Single(org => org.Id == request.TargetOrgId);
            return users.Select(user => (user, new OrganizationMemberTransfer(user.Id, user.Revision, user.Username, [.. user.OrgCodes],
                user.OrgCodes.Where(x => x != request.SourceOrgCode).Append(request.TargetOrgCode).Distinct().ToList()), target));
        }

        public Task<UserImportResult> Handle(ImportUsersRequest request, CancellationToken cancellationToken)
        {
            if (!Uow.DbContext.TryEnsureTransaction())
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "批量导入需要数据库支持事务.");
            Uow.DbContext.RequireDomainEventSuccess = true;
            var (users, errors) = UserImport.Prepare(Uow, request);
            if (errors.Count > 0) return Task.FromResult(new UserImportResult(0, errors));
            foreach (var user in users)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Uow.Create(user);
            }
            return Task.FromResult(new UserImportResult(users.Count, []));
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<IUser> Handle(ResetUserPasswordRequest request, CancellationToken cancellationToken)
        {
            var user = Uow.FindVisibleUser(Actor, request.UserId);
            user.SetPassword(request.Password);
            await user.RevokeSessionsAsync(cancellationToken);
            return user;
        }
        /// <summary>
        /// 用户组织架构更新后, 需要更新用户claim
        /// </summary>
        /// <param name="notification"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        /// <exception cref="NotImplementedException"></exception>
        public virtual async Task Handle(UserOrgChangedEvent notification, CancellationToken cancellationToken)
        {
            using var tenant = notification.TenantCode is { } code ? Uow.ServiceProvider.GetService<ICurrentTenant>()?.Change(code) : null;
            var user = Uow.Query<User>().GetById(notification.UserId);
            if (user != null)
            {
                await user.InvalidateSessionsCacheAsync(cancellationToken);
            }
        }

        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual async Task<IUser> Handle(ChangePasswordRequest request, CancellationToken cancellationToken)
        {
            var currentUser = Uow.GetCurrentUser();
            if (string.IsNullOrEmpty(currentUser?.UserId))
                throw new BusinessException(GeexExceptionType.Forbidden, message: "请先登录后再修改密码.");
            var user = Uow.Query<User>().GetById(currentUser.UserId)
                ?? throw new BusinessException(GeexExceptionType.NotFound, message: "当前账号不存在或不可访问.");
            user.ChangePassword(request.OriginPassword, request.NewPassword);
            await user.RevokeSessionsAsync(cancellationToken);
            return user;
        }
    }
}
