using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Settings;

namespace Geex.Extensions.ApprovalFlows;

public class ApprovalFlowSettings : SettingDefinition
{
    public ApprovalFlowSettings(string name, JsonNode defaultValue) : this(name, defaultValue, "流程分类配置") { }

    private ApprovalFlowSettings(string name, JsonNode defaultValue, string description)
        : base("ApprovalFlows" + name,
            [SettingScopeEnumeration.Global, SettingScopeEnumeration.Tenant], description, false, defaultValue) { }

    public static ApprovalFlowSettings Tags { get; } = new(nameof(Tags), new JsonArray());

    public static ApprovalFlowSettings FlowSubmitConfig { get; } = new(nameof(FlowSubmitConfig), new JsonObject(), "流程上报配置");

    public override Task<JsonNode?> ValidateAndNormalizeAsync(JsonNode? value, IServiceProvider services, CancellationToken cancellationToken = default)
    {
        if (this == Tags) return Task.FromResult<JsonNode?>(NormalizeTags(value));
        if (this == FlowSubmitConfig) ValidateFlowConfig(value);
        return Task.FromResult(value);
    }

    private static JsonArray NormalizeTags(JsonNode? value)
    {
        if (value is not JsonArray tags)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "流程分类须为字符串数组.");

        var normalized = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in tags)
        {
            if (item is not JsonValue tag || !tag.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
                throw InvalidTags();
            var name = text.Trim();
            if (!seen.Add(name)) throw InvalidTags();
            normalized.Add(name);
        }
        return normalized;
    }

    private static BusinessException InvalidTags() =>
        new(GeexExceptionType.ValidationFailed, message: "流程分类不能为空或重复.");

    private static void ValidateFlowConfig(JsonNode? value)
    {
        if (value is not JsonObject modules) throw InvalidFlowConfig();
        foreach (var (key, entry) in modules)
        {
            if (string.IsNullOrWhiteSpace(key) || entry is not JsonObject module ||
                !TryReadUseFlow(module, out _) ||
                Field(module, "defaultTag") is { } tag && (tag is not JsonValue text || !text.TryGetValue<string>(out _)))
                throw InvalidFlowConfig();
        }
    }

    // 调用方的 JsonObject 可能忽略大小写, 持久化后按原始键名读取.
    private static JsonNode? Field(JsonObject module, string name) =>
        module.TryGetPropertyValue(name, out var value, out var index) && module.GetAt(index).Key == name ? value : null;

    internal static bool TryReadUseFlow(JsonObject module, out bool enabled)
    {
        enabled = false;
        return Field(module, "useFlow") is JsonValue value && value.TryGetValue(out enabled);
    }

    internal static BusinessException InvalidFlowConfig() =>
        new(GeexExceptionType.ValidationFailed, message: "流程配置须为模块对象, useFlow 为布尔值, defaultTag 为文本或空值.");
}
