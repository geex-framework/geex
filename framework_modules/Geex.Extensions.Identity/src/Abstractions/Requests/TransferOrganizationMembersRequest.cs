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
    /// <summary>pims 旧契约：仅传用户 Id 列表时由 PIMS 宿主兼容处理直接按编码转移。</summary>
    public List<string>? UserIds { get; set; }
    public required List<RevisionTarget> Members { get; init; }
}

public sealed record OrganizationMemberTransfer(
    string UserId, string Revision, string Username, List<string> Before, List<string> After);
