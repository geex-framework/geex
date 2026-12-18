
using System;
using Geex.Extensions.ApprovalFlows.Core.Entities;

namespace Geex.Extensions.ApprovalFlows.Requests;

public record QueryApprovalFlowRequest
{
    public string? Tag { get; set; }
    public string? TemplateId { get; set; }
    public string? CreatorUserId { get; set; }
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
