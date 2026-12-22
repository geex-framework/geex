using System.Collections.Generic;
using MediatX;

namespace Geex.Extensions.Identity.Requests;

public sealed record PreviewUserImportRequest
{
    public List<UserImportRow> Rows { get; set; } = [];
}

public sealed record ImportUsersRequest : IRequest<UserImportResult>
{
    public List<UserImportRow> Rows { get; set; } = [];
    public UserImportReferences? References { get; set; }
}

public sealed record RoleReference(string Id, string Code);
public sealed record UserImportReferences(List<OrganizationReference> Organizations, List<RoleReference> Roles);
public sealed record UserImportPreview(List<UserImportError> Errors, UserImportReferences? References);

public sealed record UserImportRow
{
    public int RowNumber { get; set; }
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string? Nickname { get; set; }
    public string? PhoneNumber { get; set; }
    public string? Email { get; set; }
    public List<string> OrgCodes { get; set; } = [];
    public List<string> RoleCodes { get; set; } = [];
}

public sealed record UserImportError(int RowNumber, string Message);
public sealed record UserImportResult(int CreatedCount, List<UserImportError> Errors);
