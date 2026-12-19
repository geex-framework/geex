
using System.Collections.Generic;
using Geex.Extensions.ApprovalFlows.Core.Entities;

namespace Geex.Extensions.ApprovalFlows.Requests;

public record EditApprovalFlowRequest
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }
    public List<ApprovalFlowNodeData> Nodes { get; set; }
    public ApprovalFlowAssociatedEntityType? AssociatedEntityType { get; set; }
    public string? AssociatedEntityId { get; set; }
}