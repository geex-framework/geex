
using System;
using Geex.Extensions.ApprovalFlows.Core.Entities;

namespace Geex.Extensions.ApprovalFlows.Requests;

public record QueryApprovalFlowRequest
{
    public string? Tag { get; set; }
    public string? TemplateId { get; set; }
    public string? CreatorUserId { get; set; }
    /// <summary>未归档的处理中流程的当前办理人.</summary>
    public string? ActiveAuditUserId { get; set; }
    /// <summary>具有任意流程参与关系的用户, 包括发起/审批/征询/抄送/订阅.</summary>
    public string? StakeholderUserId { get; set; }
    public ApprovalFlowStatus? Status { get; set; }
    public bool? Archived { get; set; }
    public DateTimeOffset? StartTime { get; set; }
    public DateTimeOffset? EndTime { get; set; }
}

public record QueryApprovalFlowTemplateRequest
{
    public string? Name { get; set; }
    public string? Tag { get; set; }
    public string? CreatorUserId { get; set; }
    public DateTimeOffset? StartTime { get; set; }
    public DateTimeOffset? EndTime { get; set; }
    public string? OrgCode { get; set; }
}
