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
        public SettingScopeEnumeration[] ValidScopes => Name.ValidScopes;
        public bool CanRestoreTenantInheritance => RestoreRevision != null;
    }

    public record GetSettingsRequest : IRequest<IQueryable<ManagedSetting>>
    {
        /// <summary>代管的目标租户编码. 省略时按当前用户和租户解析.</summary>
        public string? TenantCode { get; set; }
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
