using HotChocolate;
using MediatX;

namespace Geex.Extensions.Identity.Requests;

/// <summary>Pass the reviewed parent or explicit null to move to the root.</summary>
public sealed record MoveOrgRequest(string Id, string Revision, Optional<OrganizationReference?> NewParent) : IRequest<bool>;
