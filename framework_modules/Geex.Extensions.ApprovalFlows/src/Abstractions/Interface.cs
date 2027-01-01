using System.Collections.Generic;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Identity.Requests;

namespace Geex.Extensions.ApprovalFlows;

public interface IApprovalFlowTemplateDate
{
    List<string> Tags => [];
    List<ApprovalFlowFormField> FormFields => [];
    string? Name { get; set; }
    string? Description { get; set; }
    List<IApprovalFlowNodeTemplateData> ApprovalFlowNodeTemplates { get; }
    OrganizationReference? Organization { get; set; }
    string? OrgCode { get => null; set { } }
}

public interface IApprovalFlowDate
{
    List<ApprovalFormValue> FormValues => [];
    string? Name { get; set; }
    string? Description { get; set; }
    List<IApprovalFlowNodeData> Nodes { get; }
    OrganizationReference? Organization { get; set; }
    string? TemplateId { get; set; }
    string? TemplateRevision { get; set; }
    public ApprovalFlowAssociatedEntityType? AssociatedEntityType { get; set; }
    public string? AssociatedEntityId { get; set; }
    public string? AssociatedEntityRevision { get; set; }
}

public interface IApprovalFlowNodeData
{
    string? Id { get; set; }
    bool? IsFromTemplate { get; set; }
    string? AuditRole { get; set; }
    string? AuditUserId { get; set; }
    string? Description { get; set; }
    string? ApprovalFlowId { get; set; }
    List<string> CarbonCopyUserIds { get; set; }
    string? Name { get; set; }
    int? Index { get; set; }
}

public interface IApprovalFlowNodeTemplateData
{
    string? AuditUserId => null;
    string? Description => null;
    List<ApprovalFormField> FormFields => [];
    string? Id { get; set; }
    string? AuditRole { get; set; }
    string? Name { get; set; }
    int? Index { get; set; }
    List<string> CarbonCopyUserIds { get; set; }
    public ApprovalFlowAssociatedEntityType? AssociatedEntityType { get; set; }
}
