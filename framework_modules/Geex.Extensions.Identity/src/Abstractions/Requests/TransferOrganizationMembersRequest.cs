using System.Collections.Generic;
using MediatX;

namespace Geex.Extensions.Identity.Requests;

public sealed record TransferOrganizationMembersRequest : IRequest<bool>
{
    public required string SourceOrgId { get; init; }
    public required string TargetOrgId { get; init; }
    public string SourceOrgCode { get; set; } = "";
    public string TargetOrgCode { get; set; } = "";
    public List<string> UserIds { get; set; } = new();
}

public sealed record OrganizationMemberTransfer(
    string UserId, string Username, List<string> Before, List<string> After);
