using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authorization.Requests;
using MediatX;

namespace Geex.Extensions.Authorization.Core.Handlers;

public class AuthorizationHandler(IRbacEnforcer enforcer, TransactionalRoleAssignments assignments)
    : IRequestHandler<CheckSubjectPermissionRequest, bool>,
      IRequestHandler<AuthorizeRequest>
{
    public Task<bool> Handle(CheckSubjectPermissionRequest request, CancellationToken cancellationToken)
        => enforcer.EnforceAsync(request.Subject, request.Permission);

    public Task Handle(AuthorizeRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        assignments.SetPermissions(request);
        return Task.CompletedTask;
    }
}
