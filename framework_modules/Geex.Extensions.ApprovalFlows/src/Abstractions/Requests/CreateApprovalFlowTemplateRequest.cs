using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.ApprovalFlows.Core.Entities;
using Geex.Extensions.Identity.Requests;

namespace Geex.Extensions.ApprovalFlows.Requests;

public record CreateApprovalFlowTemplateRequest : IApprovalFlowTemplateDate
{
    public List<string> Tags { get; set; } = [];
    public List<ApprovalFlowFormField> FormFields { get; set; } = [];
    public string Name { get; set; }
    public string Description { get; set; }
    public OrganizationReference? Organization { get; set; }
    List<IApprovalFlowNodeTemplateData> IApprovalFlowTemplateDate.ApprovalFlowNodeTemplates => this.ApprovalFlowNodeTemplates.Cast<IApprovalFlowNodeTemplateData>().ToList();
    public List<ApprovalFlowNodeTemplateData> ApprovalFlowNodeTemplates { get; set; }
}
