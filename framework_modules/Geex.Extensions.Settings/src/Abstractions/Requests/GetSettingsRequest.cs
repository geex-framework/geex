using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using MediatX;

namespace Geex.Extensions.Settings.Requests
{
    public sealed record SettingWriteTarget(SettingScopeEnumeration Scope, string? ScopedKey, string Revision);

    public sealed record ManagedSetting(string Id, SettingDefinition Name, SettingScopeEnumeration Scope, string? ScopedKey,
        JsonNode? Value, bool IsSet, SettingWriteTarget? WriteTarget, string? RestoreRevision)
    {
        public SettingValueFormat ValueFormat => Name.ValueFormat;
    }

    public record GetSettingsRequest : IRequest<IQueryable<ManagedSetting>>
    {
        public SettingScopeEnumeration? Scope { get; set; }
        public List<SettingDefinition>? SettingDefinitions { get; set; }
        public string? FilterByName { get; set; }

        public GetSettingsRequest() { }
        public GetSettingsRequest(SettingScopeEnumeration scope)
        {
            Scope = scope;
        }

        public GetSettingsRequest(SettingScopeEnumeration scope, params SettingDefinition[] settingDefinitions)
        {
            Scope = scope;
            SettingDefinitions = settingDefinitions.ToList();
        }

        public GetSettingsRequest(SettingScopeEnumeration scope, string filterByName)
        {
            Scope = scope;
            FilterByName = filterByName;
        }

    }
}
