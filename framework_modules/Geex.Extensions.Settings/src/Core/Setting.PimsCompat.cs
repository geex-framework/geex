using System.Text.Json.Nodes;

namespace Geex.Extensions.Settings.Core;

public partial class Setting
{
    /// <summary>pims 旧构造签名（迁移/种子场景），内部复用 V11 私有构造，值直接赋给 Value。</summary>
    public Setting(SettingDefinition name, JsonNode? value,
        SettingScopeEnumeration? scope = null, string? scopedKey = null)
        : this(name, scope ?? SettingScopeEnumeration.Global, scopedKey)
    {
        Value = value;
    }
}
