
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Identity.Requests;

namespace Geex.Extensions.ApprovalFlows.Requests;

public record CreateApprovalFlowRequest : IApprovalFlowDate
{
    public List<ApprovalFormValue> FormValues { get; set; } = [];
    public string Name { get; set; }
    public string? Description { get; set; }

    /// <inheritdoc />
    List<IApprovalFlowNodeData> IApprovalFlowDate.Nodes => this.Nodes.Cast<IApprovalFlowNodeData>().ToList();
    public List<ApprovalFlowNodeData> Nodes { get; set; }
    /// <inheritdoc />

    public OrganizationReference? Organization { get; set; }
    public string? TemplateId { get; set; }
    public string? TemplateRevision { get; set; }
    public ApprovalFlowAssociatedEntityType? AssociatedEntityType { get; set; }
    public string? AssociatedEntityId { get; set; }
    public string? AssociatedEntityRevision { get; set; }
}
