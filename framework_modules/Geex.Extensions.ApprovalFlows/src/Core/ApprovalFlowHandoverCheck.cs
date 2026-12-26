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
        var nodes = uow.Query<ApprovalFlowNode>().Where(x => x.AuditUserId == user.Id).ToList();
        var ids = nodes.Select(x => x.ApprovalFlowId).Distinct().ToList();
        var active = uow.Query<ApprovalFlow>().InTenant(user.TenantCode).Where(x => ids.Contains(x.Id)
            && x.Status == ApprovalFlowStatus.Processing && x.ArchivedAt == null).ToDictionary(x => x.Id);
        var count = nodes.Count(node => active.TryGetValue(node.ApprovalFlowId, out var flow) && node.IsActiveIn(flow));
        return Task.FromResult<IReadOnlyList<UserHandoverItem>>(count > 0 ? [new("待审批节点", count)] : []);
    }
}
