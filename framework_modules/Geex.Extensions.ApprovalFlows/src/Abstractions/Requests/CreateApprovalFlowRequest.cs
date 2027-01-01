
using System.Collections.Generic;
using HotChocolate;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Identity.Requests;

namespace Geex.Extensions.ApprovalFlows.Requests;

public record CreateApprovalFlowRequest : IApprovalFlowDate
{
    /// <summary>独立审批发起时必填. 同一次提交及其重试使用同一个 UUID.</summary>
    public Optional<string?> RequestNo { get; set; }
    public List<ApprovalFormValue> FormValues { get; set => field = value ?? []; } = [];
    public string Name { get; set; }
    public string? Description { get; set; }

    /// <inheritdoc />
    List<IApprovalFlowNodeData> IApprovalFlowDate.Nodes => Nodes is null ? [] : [.. Nodes];
    public List<ApprovalFlowNodeData> Nodes { get; set; }
    /// <inheritdoc />

    public OrganizationReference? Organization { get; set; }

    /// <summary>pims 旧契约：仅传组织编码。写入时映射为空 Id 的 OrganizationReference，由流程按编码校验（见 ApprovalFlow.Initialize）。</summary>
    public string? OrgCode
    {
        get => Organization?.Code;
        set => Organization = string.IsNullOrEmpty(value) ? null : new OrganizationReference("", value);
    }
    public string? TemplateId { get; set; }
    public string? TemplateRevision { get; set; }
    public ApprovalFlowAssociatedEntityType? AssociatedEntityType { get; set; }
    public string? AssociatedEntityId { get; set; }
    public string? AssociatedEntityRevision { get; set; }
}
