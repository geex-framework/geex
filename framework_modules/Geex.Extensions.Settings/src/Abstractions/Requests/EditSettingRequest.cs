using System.Text.Json.Nodes;
using HotChocolate;
using MediatX;

namespace Geex.Extensions.Settings.Requests
{
    public record EditSettingRequest : IRequest<ISetting>
    {
        public required SettingDefinition Name { get; set; }
        public required string Revision { get; set; }
        public Optional<JsonNode?> Value { get; set; }
        public string? ScopedKey { get; set; }
        public required SettingScopeEnumeration Scope { get; set; }
    }
}
