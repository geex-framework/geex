using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Identity.Requests;

namespace Geex.Extensions.ApprovalFlows.Requests;

public record EditApprovalFlowTemplateRequest : IApprovalFlowTemplateDate
{
    public List<string> Tags { get; set; } = [];
    public List<ApprovalFlowFormField> FormFields { get; set; } = [];
    public string Id { get; set; }
    public string Revision { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }

    /// <inheritdoc />
    public OrganizationReference? Organization { get; set; }
    List<IApprovalFlowNodeTemplateData> IApprovalFlowTemplateDate.ApprovalFlowNodeTemplates => ApprovalFlowNodeTemplates.Cast<IApprovalFlowNodeTemplateData>().ToList();
    public List<ApprovalFlowNodeTemplateData> ApprovalFlowNodeTemplates { get; set; }
}
