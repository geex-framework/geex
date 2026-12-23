using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.ApprovalFlows.Events;
using Geex.Extensions.Identity;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Requests;
using MediatX;
using Volo.Abp.DependencyInjection;

namespace Geex.Extensions.ApprovalFlows.Core.EventHandlers;

public class ApprovalFlowNodeEventHandler : IEventHandler<ApprovalFlowNodeStartEvent>, IEventHandler<ApprovalFlowNodeConsultRepliedEvent>, IEventHandler<ApprovalFlowNodeApprovedEvent>, IEventHandler<ApprovalFlowNodeTransferredEvent>, IEventHandler<ApprovalFlowNodeRejectedEvent>, ITransientDependency
{
    private readonly IUnitOfWork _uow;

    public ApprovalFlowNodeEventHandler(IUnitOfWork uow)
    {
        _uow = uow;
    }


    public Task Handle(ApprovalFlowNodeApprovedEvent eventData, CancellationToken cancellationToken)
    {
        var node = _uow.Query<ApprovalFlowNode>().GetById(eventData.ApprovalFlowNodeId);
        if (node.NextNode == null) return Task.CompletedTask;
        var flow = node.ApprovalFlow.Value;
        return Notify(flow, node.CarbonCopyUserIds, node.AuditUserId, MessageSeverityType.Success,
            $"【工作流】{flow.Name} 的节点 {node.Name} 已通过, 流程仍在办理中.");
    }

    public Task Handle(ApprovalFlowNodeRejectedEvent eventData, CancellationToken cancellationToken)
    {
        var flow = eventData.Nodes[0].ApprovalFlow.Value;
        return Notify(flow, eventData.Nodes.SelectMany(node => node.CarbonCopyUserIds), eventData.ActorId,
            MessageSeverityType.Warn, $"【工作流】{flow.Name} 的审批被驳回.");
    }

    private async Task Notify(ApprovalFlow flow, IEnumerable<string> copies, string actorId,
        MessageSeverityType severity, string text)
    {
        var recipients = copies.Append(flow.CreatorUserId)
            .Where(id => !string.IsNullOrEmpty(id) && id != actorId).Distinct().ToArray();
        if (recipients.Length == 0) return;
        var message = await _uow.Request(new CreateMessageRequest
        {
            Severity = severity, Text = text, Meta = new JsonObject([new("ApprovalFlowId", flow.Id)])
        });
        await _uow.Request(new SendNotificationMessageRequest { MessageId = message.Id, Revision = message.Revision, ToUserIds = [.. recipients] });
    }

    public async Task Handle(ApprovalFlowNodeTransferredEvent eventData, CancellationToken cancellationToken)
    {
        var node = _uow.Query<ApprovalFlowNode>().GetById(eventData.ApprovalFlowNodeId);
        var originUserName = _uow.Query<IUser>().GetById(eventData.OriginUserId).Nickname;
        var messageEntity = await _uow.Request(new CreateMessageRequest()
        {
            Severity = MessageSeverityType.Warn,
            Text = $"【工作流】:{node.ApprovalFlow.Value.Name} 的审批权限已由 {originUserName} 移交给您.",
            Meta = new JsonObject([new("ApprovalFlowId", node.ApprovalFlowId)]),
        });
        await _uow.Request(new SendNotificationMessageRequest()
        {
            MessageId = messageEntity.Id,
            Revision = messageEntity.Revision,
            ToUserIds = [eventData.NewUserId]
        });
    }

    public async Task Handle(ApprovalFlowNodeStartEvent eventData, CancellationToken cancellationToken)
    {
        var node = _uow.Query<ApprovalFlowNode>().GetById(eventData.ApprovalFlowNodeId);
        var messageEntity = await _uow.Request(new CreateMessageRequest()
        {
            Severity = MessageSeverityType.Warn,
            Text = $"【工作流】:{node.ApprovalFlow.Value.Name} 需要您进行审批, 请尽快处理.",
            Meta = new JsonObject([new("ApprovalFlowId", node.ApprovalFlowId)]),
        });
        await _uow.Request(new SendNotificationMessageRequest()
        {
            MessageId = messageEntity.Id,
            Revision = messageEntity.Revision,
            ToUserIds = [node.AuditUserId]
        });
    }

    public async Task Handle(ApprovalFlowNodeConsultRepliedEvent eventData, CancellationToken cancellationToken)
    {
        var node =  _uow.Query<ApprovalFlowNode>().GetById(eventData.ApprovalFlowNodeId);
        var messageEntity = await _uow.Request(new CreateMessageRequest()
        {
            Severity = MessageSeverityType.Warn,
            Text = $"【工作流】:{node.ApprovalFlow.Value.Name} 的征询意见已回复, 请确认.",
            Meta = new JsonObject([new("ApprovalFlowId", node.ApprovalFlowId)]),
        });
        await _uow.Request(new SendNotificationMessageRequest()
        {
            MessageId = messageEntity.Id,
            Revision = messageEntity.Revision,
            ToUserIds = [node.AuditUserId]
        });
    }

}
