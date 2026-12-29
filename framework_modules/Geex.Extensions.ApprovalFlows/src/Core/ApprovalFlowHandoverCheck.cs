using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Identity;
using Geex.MultiTenant;

namespace Geex.Extensions.ApprovalFlows;

internal sealed class ApprovalFlowHandoverCheck(IUnitOfWork uow) : IUserHandoverCheck
{
    public Task<IReadOnlyList<UserHandoverItem>> CheckAsync(IUser user, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var count = uow.Query<ApprovalFlow>().InTenant(user.TenantCode).ForActiveAuditor(uow, user.Id).Count();
        return Task.FromResult<IReadOnlyList<UserHandoverItem>>(count > 0 ? [new("pendingApprovals", count)] : []);
    }
}
