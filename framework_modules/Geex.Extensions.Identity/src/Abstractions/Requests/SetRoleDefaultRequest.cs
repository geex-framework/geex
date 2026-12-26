namespace Geex.Extensions.Identity.Requests;

public sealed record SetRoleDefaultRequest(string RoleId, string Revision, string DefaultRoleRevision);
