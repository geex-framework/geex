
using System.Collections.Generic;
using Geex.Extensions.ApprovalFlows.Core.Entities;

namespace Geex.Extensions.ApprovalFlows.Requests;

public record EditApprovalFlowRequest
{
    public string Id { get; set; }
    /// <summary>打开编辑页时的流程版本. 只有尚未生成版本的历史记录使用空字符串.</summary>
    public required string Revision { get; init; }
    public string Name { get; set; }
    public string Description { get; set; }
    public List<ApprovalFlowNodeData> Nodes { get; set; }
    public ApprovalFlowAssociatedEntityType? AssociatedEntityType { get; set; }
    public string? AssociatedEntityId { get; set; }
}
