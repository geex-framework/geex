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
        IRequestHandler<AssignRoleRequest, bool>,
        IRequestHandler<AssignOrgRequest, bool>,
        IRequestHandler<ChangeOrganizationMembersRequest, bool>,
        IRequestHandler<TransferOrganizationMembersRequest, bool>,
        IRequestHandler<ImportUsersRequest, UserImportResult>,
        IRequestHandler<EditUserRequest, IUser>,
        IRequestHandler<ResetUserPasswordRequest, IUser>,
        IRequestHandler<DeleteUserRequest, bool>,
        IRequestHandler<ChangePasswordRequest, IUser>,
        IEventHandler<UserOrgChangedEvent>,
        ICommonHandler<IUser, User>
    {
        public IUnitOfWork Uow { get; }
        private ICurrentUser Actor => Uow.ServiceProvider.GetRequiredService<ICurrentUser>();
        private UserChangeHistory History => Uow.ServiceProvider.GetRequiredService<UserChangeHistory>();
        private DateTimeOffset Now => Uow.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();

        public UserHandler(IUnitOfWork uow) => Uow = uow;
        /// <summary>Handles a request</summary>
        /// <param name="request">The request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>Response from the request</returns>
        public virtual Task<bool> Handle(AssignRoleRequest request, CancellationToken cancellationToken)
        {
            var users = ReviewedUsers(request.Targets);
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
        public virtual async Task<IUser> Handle(EditUserRequest request, CancellationToken cancellationToken)
        {
            if (Uow.DbContext.SupportTransaction && !Uow.DbContext.Session.IsInTransaction)
                Uow.DbContext.Session.StartTransaction();
            var user = Uow.FindVisibleUser(Actor, request.Id);
            var before = History.Capture(user);
            await user.EditAsync(request, Now, cancellationToken);
            History.Record(user, before, "编辑用户");
            return user;
        }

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
            foreach (var group in request.UserOrgsMap.GroupBy(x => users[x.UserId].TenantCode ?? ""))
                Uow.RequireSelectedOrganizations(group.Key, group.SelectMany(x => x.Organizations));

            foreach (var item in request.UserOrgsMap)
            {
                var user = users[item.UserId];
                var before = History.Capture(user);
                user.ApplyValidatedOrgs(item.Organizations.Select(org => org.Code).Distinct().ToList());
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
            users.RequireRevisions(targets);
            return users;
        }

        public Task<bool> Handle(ChangeOrganizationMembersRequest request, CancellationToken cancellationToken)
        {
            var ids = request.UserIds?.Distinct().ToList();
            if (ids is not { Count: > 0 and <= 200 } || request.Organization == null)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择有效组织及 1-200 名用户.");
            var users = Uow.VisibleUsers(Actor).Where(x => ids.Contains(x.Id)).ToList();
            if (users.Count != ids.Count)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分用户不存在或不可访问, 请刷新后重试.");
            var code = Uow.RequireSelectedOrganizations(users.MemberTenant(), [request.Organization]).Single();
            foreach (var user in users)
            {
                var before = History.Capture(user);
                var next = request.Add ? user.OrgCodes.Append(code).Distinct().ToList()
                    : user.OrgCodes.Where(x => x != code).ToList();
                if (user.OrgCodes.SequenceEqual(next)) continue;
                user.ApplyValidatedOrgs(next);
                History.Record(user, before, request.Add ? "添加组织成员" : "移出组织成员");
            }
            return Task.FromResult(true);
        }

        public Task<bool> Handle(TransferOrganizationMembersRequest request, CancellationToken cancellationToken)
        {
            if (!Uow.DbContext.SupportTransaction)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "转移组织成员需要数据库支持事务.");
            Uow.DbContext.RequireDomainEventSuccess = true;
            if (!Uow.DbContext.Session.IsInTransaction)
                Uow.DbContext.Session.StartTransaction();
            foreach (var (user, transfer) in PrepareTransfer(Uow, request))
            {
                var before = History.Capture(user);
                user.ApplyValidatedOrgs(transfer.After);
                History.Record(user, before, "转移组织成员");
            }
            return Task.FromResult(true);
        }

        internal static IEnumerable<(User User, OrganizationMemberTransfer Transfer)> PrepareTransfer(
            IUnitOfWork uow, OrganizationTransferScope request)
        {
            IEnumerable<string> selected = request switch
            {
                PreviewOrganizationMemberTransferRequest preview => preview.UserIds,
                TransferOrganizationMembersRequest confirmation => confirmation.Members.Select(x => x.Id),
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
            uow.RequireSelectedOrganizations(users.MemberTenant(),
                [new(request.SourceOrgId, request.SourceOrgCode), new(request.TargetOrgId, request.TargetOrgCode)],
                request is PreviewOrganizationMemberTransferRequest ? OrganizationSelection.TransferPreview : OrganizationSelection.TransferConfirmation);
            return users.Select(user => (user, new OrganizationMemberTransfer(user.Id, user.Revision, user.Username, [.. user.OrgCodes],
                user.OrgCodes.Where(x => x != request.SourceOrgCode).Append(request.TargetOrgCode).Distinct().ToList())));
        }

        public Task<UserImportResult> Handle(ImportUsersRequest request, CancellationToken cancellationToken)
        {
            if (!Uow.DbContext.SupportTransaction)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "批量导入需要数据库支持事务.");
            Uow.DbContext.RequireDomainEventSuccess = true;
            if (!Uow.DbContext.Session.IsInTransaction) Uow.DbContext.Session.StartTransaction();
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

        /// <inheritdoc />
        public async Task<bool> Handle(DeleteUserRequest request, CancellationToken cancellationToken)
        {
            var user = Uow.FindVisibleUser(Actor, request.Id);
            await user.DeleteAsync(cancellationToken);
            return true;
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
