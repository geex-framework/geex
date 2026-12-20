using System;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Geex.Storage;

namespace Geex.Extensions.Settings.Core;

[DebuggerDisplay("{Name}")]
public partial class Setting : Entity<Setting>, ISetting
{
    private Setting(SettingDefinition name, SettingScopeEnumeration scope, string? scopedKey)
    {
        Name = name;
        Scope = scope;
        ScopedKey = scopedKey;
    }

    public SettingDefinition Name { get; private set; }
    public SettingScopeEnumeration[] ValidScopes => Name.ValidScopes;
    public SettingScopeEnumeration Scope { get; private set; }
    public string? ScopedKey { get; private set; }
    public JsonNode? Value { get => field?.DeepClone(); private set; }

    internal static Setting FromDefault(SettingDefinition definition, SettingScopeEnumeration scope, string? key)
        => new(definition, scope, key) { Value = definition.DefaultValue };

    internal static async Task<Setting> CreateAsync(SettingDefinition definition, SettingScopeEnumeration scope,
        string? key, JsonNode? value, IServiceProvider services, CancellationToken cancellationToken)
    {
        var setting = new Setting(definition, scope, key);
        await setting.SetValueAsync(value, services, cancellationToken);
        return setting;
    }

    internal async Task SetValueAsync(JsonNode? value, IServiceProvider services, CancellationToken cancellationToken)
    {
        // 异步校验期间调用方仍可修改输入. 只有校验成功的快照才能进入跟踪状态.
        var candidate = value?.DeepClone();
        var normalized = await Name.ValidateAndNormalizeAsync(candidate, services, cancellationToken);
        Value = normalized?.DeepClone();
    }
}
