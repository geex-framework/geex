using System.Collections.Generic;
using Geex.MultiTenant;
using HotChocolate;
using MediatX;

namespace Geex.Extensions.Requests.MultiTenant;

public sealed record TenantPermissionChange(string Version, List<AppPermission> AllowedPermissions);

public record EditTenantRequest : IRequest<ITenant>
{
    public string Code { get; set; }
    public string? Revision { get; set; }
    public Optional<string?> Name { get; set; }
    public Optional<TenantPermissionChange?> PermissionLimit { get; set; }
}
