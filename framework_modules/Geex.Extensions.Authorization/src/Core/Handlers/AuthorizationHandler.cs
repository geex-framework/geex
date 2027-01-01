using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using MediatX;

namespace Geex.Extensions.Authorization.Core.Handlers;

public class AuthorizationHandler(IRbacEnforcer enforcer)
    : IRequestHandler<CheckSubjectPermissionRequest, bool>,
      IRequestHandler<AuthorizeRequest>,
      IRequestHandler<GetSubjectPermissionsRequest, IEnumerable<string>>
{
    public Task<bool> Handle(CheckSubjectPermissionRequest request, CancellationToken cancellationToken)
        => enforcer.EnforceAsync(request.Subject, request.Permission);

    /// <summary>pims 旧契约：查询目标权限全集（超管返回全部动态权限，其余按隐式权限计算）。</summary>
    public Task<IEnumerable<string>> Handle(GetSubjectPermissionsRequest request, CancellationToken cancellationToken)
    {
        if (request.Subject == GeexConstants.SuperAdminId)
            return Task.FromResult<IEnumerable<string>>(AppPermission.DynamicValues.Select(x => x.Value).ToList());
        return Task.FromResult<IEnumerable<string>>(enforcer.GetImplicitPermissionsForUser(request.Subject));
    }

    public async Task Handle(AuthorizeRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.PermissionRevision))
        {
            // pims 旧调用未传 PermissionRevision：按旧直写契约全量写入且不受租户权限目录上限拦截。
            await enforcer.SetPermissionsAsync(request.Target, request.AllowedPermissions.Select(p => p.Value));
            return;
        }
        enforcer.SetPermissions(request);
        return Task.CompletedTask;
    }
}
