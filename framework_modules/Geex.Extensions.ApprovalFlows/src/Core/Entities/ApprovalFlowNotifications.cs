using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Requests;

namespace Geex.Extensions.ApprovalFlows.Core.Entities;

internal static class ApprovalFlowNotifications
{
    internal static async Task SendApprovalNotificationAsync(this IUnitOfWork work, string flowId,
        List<string> recipients, MessageSeverityType severity, string text)
    {
        var message = await work.Request(new CreateMessageRequest
        {
            Severity = severity, Text = text, Meta = new JsonObject { ["ApprovalFlowId"] = flowId }
        });
        // 撤回时即使没有抄送人, 也要保留正文.
        if (recipients.Count == 0) return;
        await work.Request(new SendNotificationMessageRequest
        {
            MessageId = message.Id, Revision = message.Revision, ToUserIds = recipients
        });
    }
}
