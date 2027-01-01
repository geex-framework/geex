using System.Collections.Generic;
using HotChocolate;
using MediatX;

namespace Geex.Extensions.Identity.Requests
{
    public sealed record CreateRoleRequest : IRequest<IRole>
    {
        public string RoleCode { get; set; }
        public string RoleName { get; set; }
        public bool? IsDefault { get; set; }
        public string? DefaultRoleRevision { get; init; }
        public Optional<List<AppPermission>?> AllowedPermissions { get; set; }
    }
}
