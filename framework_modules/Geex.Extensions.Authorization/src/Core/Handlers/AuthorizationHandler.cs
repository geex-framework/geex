using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authorization.Events;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using MediatX;

namespace Geex.Extensions.Authorization.Core.Handlers;

public class AuthorizationHandler(IRbacEnforcer enforcer, IUnitOfWork uow, TransactionalRoleAssignments assignments)
    : IRequestHandler<UserRoleChangeRequest>,
      IRequestHandler<CheckSubjectPermissionRequest, bool>,
      IRequestHandler<GetSubjectPermissionsRequest, IEnumerable<string>>,
      IRequestHandler<AuthorizeRequest>
{
    public Task<bool> Handle(CheckSubjectPermissionRequest request, CancellationToken cancellationToken)
        => enforcer.EnforceAsync(request.Subject, request.Permission);

    public Task Handle(UserRoleChangeRequest request, CancellationToken cancellationToken)
    {
        assignments.Set(request.UserId, request.RoleIds);
        InvalidateSessionsAfterSave([request.UserId]);
        return Task.CompletedTask;
    }

    public Task<IEnumerable<string>> Handle(GetSubjectPermissionsRequest request, CancellationToken cancellationToken)
        => Task.FromResult<IEnumerable<string>>(request.Subject == GeexConstants.SuperAdminId
            ? AppPermission.DynamicValues.Select(x => x.Value)
            // 共用权限来源的匹配结果展开字段通配策略. 全局策略不属于角色或用户的授权集合.
            : enforcer.GetPermissionSources(request.Subject)
                .Where(entry => entry.Value.Any(owner => owner != "*" || owner == request.Subject))
                .Select(entry => entry.Key));

    public async Task Handle(AuthorizeRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.Target))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "授权对象不能为空.");

        var permissions = request.AllowedPermissions.DistinctBy(x => x.Value).ToArray();
        assignments.SetPermissions(request.Target, permissions);
        InvalidateSessionsAfterSave(request.AuthorizeTargetType == AuthorizeTargetType.Role
            ? enforcer.GetUsersForRole(request.Target) : [request.Target]);
        await uow.Notify(new PermissionChangedEvent(request.Target, permissions.Select(x => x.Value).ToArray()), cancellationToken);
    }

    private void InvalidateSessionsAfterSave(List<string> userIds)
    {
        if (userIds.Count == 0) return;
        foreach (var session in uow.Query<UserSession>().Where(x => userIds.Contains(x.UserId)).ToList())
            session.InvalidateAfterSave();
    }
}
