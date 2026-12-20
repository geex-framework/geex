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
        IEventHandler<OrgCodeChangedEvent>,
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
            var users = Uow.VisibleUsers(Actor).Where(x => request.UserIds.Contains(x.Id)).ToList();
            if (users.Count != request.UserIds.Distinct().Count())
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分用户不存在或不可访问, 请刷新后重试.");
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
            var ids = request.UserOrgsMap.Select(x => x.UserId).Distinct().ToList();
            var users = Uow.VisibleUsers(Actor).Where(x => ids.Contains(x.Id)).ToList().ToDictionary(x => x.Id);
            if (users.Count != ids.Count)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分用户不存在或不可访问, 请刷新后重试.");
            foreach (var group in request.UserOrgsMap.GroupBy(x => users[x.UserId].TenantCode ?? ""))
                Uow.RequireOrganizations(group.Key, group.SelectMany(x => x.OrgCodes));

            foreach (var item in request.UserOrgsMap)
            {
                var user = users[item.UserId];
                var before = History.Capture(user);
                user.ApplyValidatedOrgs(item.OrgCodes.Distinct().ToList());
                History.Record(user, before, "组织分配");
            }
            return Task.FromResult(true);
        }

        public Task<bool> Handle(ChangeOrganizationMembersRequest request, CancellationToken cancellationToken)
        {
            var ids = request.UserIds.Distinct().ToList();
            if (ids.Count == 0 || ids.Count > 200 || string.IsNullOrWhiteSpace(request.OrgCode))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择有效组织及 1-200 名用户.");
            var users = Uow.VisibleUsers(Actor).Where(x => ids.Contains(x.Id)).ToList();
            if (users.Count != ids.Count)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分用户不存在或不可访问, 请刷新后重试.");
            Uow.RequireOrganizations(users.MemberTenant(), [request.OrgCode]);
            foreach (var user in users)
            {
                var before = History.Capture(user);
                var next = request.Add ? user.OrgCodes.Append(request.OrgCode).Distinct().ToList()
                    : user.OrgCodes.Where(x => x != request.OrgCode).ToList();
                if (user.OrgCodes.SequenceEqual(next)) continue;
                user.ApplyValidatedOrgs(next);
                History.Record(user, before, request.Add ? "添加组织成员" : "移出组织成员");
            }
            return Task.FromResult(true);
        }

        public Task<bool> Handle(TransferOrganizationMembersRequest request, CancellationToken cancellationToken)
        {
            Uow.DbContext.RequireDomainEventSuccess = true;
            if (Uow.DbContext.SupportTransaction && !Uow.DbContext.Session.IsInTransaction)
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
            IUnitOfWork uow, TransferOrganizationMembersRequest request)
        {
            var ids = (request.UserIds ?? new List<string>()).Distinct().ToList();
            if (ids.Count == 0 || ids.Count > 200 || string.IsNullOrWhiteSpace(request.SourceOrgCode)
                || string.IsNullOrWhiteSpace(request.TargetOrgCode) || request.SourceOrgCode == request.TargetOrgCode)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择不同的来源和目标组织及 1-200 名用户.");
            var users = uow.VisibleUsers(uow.ServiceProvider.GetRequiredService<ICurrentUser>()).Where(x => ids.Contains(x.Id)).ToList();
            if (users.Count != ids.Count || users.Any(x => !x.OrgCodes.Contains(request.SourceOrgCode)))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "所选成员已发生变化或不可访问, 请刷新后重试.");
            uow.RequireOrganizations(users.MemberTenant(), [request.SourceOrgCode, request.TargetOrgCode]);
            return users.Select(user => (user, new OrganizationMemberTransfer(user.Id, user.Username, [.. user.OrgCodes],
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

        /// <summary>
        /// 组织架构更新后更新所有用户已拥有的组织架构信息
        /// </summary>
        /// <param name="notification"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        public virtual Task Handle(OrgCodeChangedEvent notification, CancellationToken cancellationToken)
        {
            using var tenant = Uow.ServiceProvider.GetService<ICurrentTenant>()?.Change(notification.TenantCode ?? string.Empty);
            var users = Uow.Query<User>().InTenant(notification.TenantCode).Where(x => x.OrgCodes.Contains(notification.OldOrgCode)).ToList();
            foreach (var user in users)
            {
                // 子树改码逐个分派事件, 同一用户的其余旧编码可能还在等待替换.
                user.ApplyValidatedOrgs(user.OrgCodes.Select(code =>
                    code == notification.OldOrgCode ? notification.NewOrgCode : code).Distinct().ToList());
            }
            return Task.CompletedTask;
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
