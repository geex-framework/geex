using System.Collections.Generic;
using MediatX;

namespace Geex.Extensions.Identity.Requests;

public abstract record OrganizationTransferScope
{
    public required string SourceOrgId { get; init; }
    public required string TargetOrgId { get; init; }
    public string SourceOrgCode { get; set; } = "";
    public string TargetOrgCode { get; set; } = "";
}

public sealed record PreviewOrganizationMemberTransferRequest : OrganizationTransferScope
{
    public required List<string> UserIds { get; init; }
}

public sealed record TransferOrganizationMembersRequest : OrganizationTransferScope, IRequest<bool>
{
    public required List<RevisionTarget> Members { get; init; }
}

public sealed record OrganizationMemberTransfer(
    string UserId, string Revision, string Username, List<string> Before, List<string> After);
