using System.Collections.Generic;
using HotChocolate;

namespace Geex.Extensions.Identity.Requests
{
    public sealed record CreateRoleRequest
    {
        public string RoleCode { get; set; }
        public string RoleName { get; set; }
        public bool? IsDefault { get; set; }
        public string? DefaultRoleRevision { get; init; }
        public Optional<List<AppPermission>?> AllowedPermissions { get; set; }
    }
}
