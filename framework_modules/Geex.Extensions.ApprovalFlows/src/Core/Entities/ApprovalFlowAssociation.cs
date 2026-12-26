using Geex.Storage;

namespace Geex.Extensions.ApprovalFlows.Core.Entities;

public partial class ApprovalFlowAssociation : Entity<ApprovalFlowAssociation>
{
    public string Key { get; set; } = "";
    public string FlowId { get; set; } = "";
    public string PreviousFlowId { get; set; } = "";
}
