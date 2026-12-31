using System.Collections.Generic;
using MediatX;

namespace Geex.Extensions.Identity.Requests;

public sealed record ChangeOrganizationMembersRequest : IRequest<bool>
{
    public required OrganizationReference Organization { get; set; }
    public required List<string> UserIds { get; set; }
    public required bool Add { get; set; }
}
