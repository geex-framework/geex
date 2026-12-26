using System.Text.Json.Nodes;
using HotChocolate;
using MongoDB.Entities;

namespace Geex.Extensions.Settings
{
    public interface ISetting : IEntityBase
    {
        SettingScopeEnumeration Scope { get; }
        string? ScopedKey { get; }
        [GraphQLIgnore]
        string OverrideRevision { get; }
        /// <summary>当前值的独立快照. 修改后通过 ISettingService.SetAsync 提交.</summary>
        JsonNode? Value { get; }
        SettingDefinition Name { get; }
    }
}
