using System.Linq;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using PredicateBuilder = MongoDB.Entities.Utilities.PredicateBuilder;

namespace Geex.Extensions.ApprovalFlows;

internal static class ApprovalFlowQueries
{
    internal static IQueryable<ApprovalFlow> ForActiveAuditor(this IQueryable<ApprovalFlow> flows, IUnitOfWork work, string userId)
    {
        var assignments = work.Query<ApprovalFlowNode>()
            .Where(node => node.AuditUserId == userId)
            .Select(node => new { node.ApprovalFlowId, node.Index, node.NodeStatus })
            .AsEnumerable()
            .Where(node => !ApprovalFlowNode.HasCompleted(node.NodeStatus));
        // 同一人可能在不同流程的不同步骤办理. 必须成对匹配流程和当前节点序号.
        var current = PredicateBuilder.New<ApprovalFlow>(false);
        foreach (var step in assignments.GroupBy(node => node.Index))
        {
            var index = step.Key;
            var ids = step.Select(node => node.ApprovalFlowId).Distinct().ToArray();
            current.Or(flow => flow.ActiveIndex == index && ids.Contains(flow.Id));
        }
        return flows.Where(flow => flow.Status == ApprovalFlowStatus.Processing && flow.ArchivedAt == null)
            .Where(current);
    }

    internal static IQueryable<ApprovalFlow> ForStakeholder(this IQueryable<ApprovalFlow> flows, IUnitOfWork work, string userId)
    {
        var ids = work.Query<ApprovalFlowUserRef>().Where(link => link.UserId == userId)
            .Select(link => link.ApprovalFlowId).AsEnumerable().Distinct().ToArray();
        return flows.Where(flow => ids.Contains(flow.Id));
    }
}
