using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Messaging;
using Geex.Extensions.ApprovalFlows.Events;
using MediatX;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;

namespace Geex.Extensions.ApprovalFlows.Core.EventHandlers;

public class ApprovalFlowEventHandler :
    IEventHandler<ApprovalFlowFinishEvent>,
    IEventHandler<ApprovalFlowClosedEvent>,
    ITransientDependency
{
    private readonly IUnitOfWork _uow;

    public ApprovalFlowEventHandler(IUnitOfWork uow)
    {
        _uow = uow;
    }

    public async Task Handle(ApprovalFlowFinishEvent eventData, CancellationToken cancellationToken)
    {
        var flow = eventData.ApprovalFlow;
        if (flow == null || ((global::MongoDB.Entities.IEntityBase)flow).DbContext == null) return;
        var final = flow.Nodes.ToList().LastOrDefault();
        if (final == null) return;
        var recipients = final.CarbonCopyUserIds.Where(id => id != final.AuditUserId)
            .Append(flow.CreatorUserId).OfType<string>().Where(id => id.Length > 0).Distinct().ToList();
        if (recipients.Count == 0) return;
        await _uow.SendApprovalNotificationAsync(flow.Id, recipients, MessageSeverityType.Success,
            $"【工作流】{flow.Name} 审批完成.");
    }

    public async Task Handle(ApprovalFlowClosedEvent eventData, CancellationToken cancellationToken)
    {
        var flow = eventData.ApprovalFlow;
        if (flow == null || ((global::MongoDB.Entities.IEntityBase)flow).DbContext == null) return;
        var recipients = flow.Stakeholders
            .Select(x => x.UserId)
            .Where(x => !string.IsNullOrEmpty(x))
            .Distinct()
            .ToList();
        if (recipients.Count == 0 && !string.IsNullOrEmpty(flow.CreatorUserId))
            recipients.Add(flow.CreatorUserId);
        await _uow.SendApprovalNotificationAsync(flow.Id, recipients, MessageSeverityType.Warn,
            $"【工作流】:{flow.Name} 已关闭并归档.");
    }
}
