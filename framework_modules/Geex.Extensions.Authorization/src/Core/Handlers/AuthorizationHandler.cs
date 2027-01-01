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

    public Task Handle(AuthorizeRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        enforcer.SetPermissions(request);
        return Task.CompletedTask;
    }
}
