using System.Collections.Generic;
using HotChocolate;

namespace Geex.Extensions.Identity.Requests
{
    public sealed record UpdateRoleRequest
    {
        public string Id { get; set; }
        public Optional<string?> Name { get; set; }
        public Optional<string?> Code { get; set; }
        public Optional<string?> Description { get; set; }
        public Optional<bool?> IsDefault { get; set; }
        public Optional<bool?> IsEnabled { get; set; }
        public Optional<List<AppPermission>?> AllowedPermissions { get; set; }
        public string? PermissionRevision { get; set; }
    }
}
