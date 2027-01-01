using System.Collections.Generic;
using MediatX;

namespace Geex.Extensions.Identity.Requests;

public sealed record ChangeOrganizationMembersRequest : IRequest<bool>
{
    public required OrganizationReference Organization { get; set; }
    /// <summary>pims 旧契约：仅传组织编码（在 PIMS 宿主兼容模式下替代 Organization 引用）。</summary>
    public string? OrgCode { get; set; }
    public required List<string> UserIds { get; set; }
    public required bool Add { get; set; }
}
