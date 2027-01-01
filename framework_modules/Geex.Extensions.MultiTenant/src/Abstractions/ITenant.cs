using System.Text.Json.Nodes;
using MongoDB.Entities;

namespace Geex.MultiTenant
{
    public interface ITenant : IRevisioned
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public bool IsEnabled { get; set; }
        [HotChocolate.GraphQLIgnore]
        new string Revision { get; set; }
        [HotChocolate.GraphQLIgnore]
        string? SessionStamp { get; }
        [HotChocolate.GraphQLIgnore]
        string[]? PermissionLimit { get; }
        public JsonNode? ExternalInfo { get; set; }
    }
}
