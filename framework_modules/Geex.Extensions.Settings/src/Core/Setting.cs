using System;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Geex.Storage;
using HotChocolate;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Entities;

namespace Geex.Extensions.Settings.Core;

[DebuggerDisplay("{Name}")]
public partial class Setting : Entity<Setting>, ISetting, IRevisioned, IRevisionChangeTarget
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
    string? IRevisionChangeTarget.TargetTenantCode => Scope == SettingScopeEnumeration.Tenant ? ScopedKey : null;
    public JsonNode? Value { get => field?.DeepClone(); private set; }

    [GraphQLIgnore]
    public string Revision { get; set => field = value ?? ""; } = "";

    // 空字符串只代表尚无覆盖. 旧记录在首次写入版本前使用其唯一 ID.
    [BsonIgnore, GraphQLIgnore]
    public string OverrideRevision => string.IsNullOrEmpty(Revision) ? Id ?? "" : Revision;

    internal static Setting FromDefault(SettingDefinition definition, SettingScopeEnumeration scope, string? key)
        => new(definition, scope, key) { Value = definition.DefaultValue };

    internal static async Task<Setting> CreateAsync(SettingDefinition definition, SettingScopeEnumeration scope,
        string? key, JsonNode? value, IServiceProvider services, CancellationToken cancellationToken)
    {
        var setting = new Setting(definition, scope, key);
        await setting.SetValueAsync(value, services, cancellationToken);
        return setting;
    }

    // pims 旧调用兼容（迁移/种子直接改值）：开放为 public，调用方与 ISettingService.SetAsync 共用同一实现。
    public async Task SetValueAsync(JsonNode? value, IServiceProvider services, CancellationToken cancellationToken)
    {
        // 异步校验期间调用方仍可修改输入. 只有校验成功的快照才能进入跟踪状态.
        var candidate = value?.DeepClone();
        var normalized = await Name.ValidateAndNormalizeAsync(candidate, services, cancellationToken);
        Value = normalized?.DeepClone();
    }
}
