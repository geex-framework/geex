using System.Text.Json;
using System.Text.Json.Nodes;

using System;
using System.Threading;
using System.Threading.Tasks;

namespace Geex.Extensions.Settings
{
    public enum SettingValueFormat
    {
        Text,
        Json,
        JsonArray
    }

    public class SettingDefinition : Enumeration<SettingDefinition>
    {
        public string Description { get; }
        public SettingScopeEnumeration[] ValidScopes { get; }
        public bool IsHiddenForClients { get; }
        public SettingValueFormat ValueFormat { get; }
        private readonly JsonNode? _defaultValue;
        /// <summary>默认值的独立快照.</summary>
        public JsonNode? DefaultValue => _defaultValue?.DeepClone();

        /// <summary>返回校验后可保存的完整值. 若输入无效, 则设置定义应抛出业务校验异常.</summary>
        public virtual Task<JsonNode?> ValidateAndNormalizeAsync(JsonNode? value, IServiceProvider services, CancellationToken cancellationToken = default)
            => Task.FromResult(value);

        public SettingDefinition(string name, SettingScopeEnumeration[]? validScopes = default, string? description = null, bool isHiddenForClients = false, JsonNode? defaultValue = null, SettingValueFormat? valueFormat = null) : base(name, name)
        {
            Description = description ?? name;
            ValidScopes = validScopes ?? new[] { SettingScopeEnumeration.Global, SettingScopeEnumeration.User, };
            IsHiddenForClients = isHiddenForClients;
            _defaultValue = defaultValue?.DeepClone();
            ValueFormat = valueFormat ?? (defaultValue == null || defaultValue.GetValueKind() == JsonValueKind.String
                ? SettingValueFormat.Text : SettingValueFormat.Json);
        }
    }
}
