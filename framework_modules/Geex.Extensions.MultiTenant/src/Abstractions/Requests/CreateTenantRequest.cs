using System.Collections.Generic;
using System.Text.Json.Nodes;
using Geex.MultiTenant;
using MediatX;

namespace Geex.Extensions.Requests.MultiTenant
{
    public sealed record TenantInitialization
    {
        public required string AdminUsername { get; init; }
        public required string Password { get; init; }
        public required List<AppPermission> AllowedPermissions { get; init; }
    }

    public record CreateTenantRequest : IRequest<ITenant>
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public JsonNode? ExternalInfo { get; set; }
        public TenantInitialization? Initialization { get; init; }
    }
}
