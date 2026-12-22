using System.Text.Json;
using System.Text.Json.Nodes;

namespace Geex.Common;

/// <summary>Shape consumed by the Geex admin menu at sign-in. Null or [] selects the built-in menu.</summary>
public static class AdminMenuSetting
{
    public static void Validate(JsonNode? value)
    {
        if (value != null) ValidateItems(value, "value");
    }

    private static void ValidateItems(JsonNode items, string path)
    {
        if (items is not JsonArray array) throw Invalid(path, "应为菜单数组.");
        for (var i = 0; i < array.Count; i++)
        {
            var at = $"{path}[{i}]";
            if (array[i] is not JsonObject item) throw Invalid(at, "应为菜单项.");
            if (!HasText(item, "text") && !HasText(item, "i18n"))
                throw Invalid(at, "请填写显示名 text 或语言键 i18n.");
            foreach (var key in new[] { "text", "i18n", "link", "externalLink" })
                if (item[key] != null && !HasText(item, key)) throw Invalid($"{at}.{key}", "应为非空文本.");
            if (item["group"] != null && item["group"]!.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                throw Invalid($"{at}.group", "应为布尔值.");
            if (item["children"] is { } children) ValidateItems(children, $"{at}.children");
            if (!HasText(item, "link") && !HasText(item, "externalLink") && item["children"] is not JsonArray)
                throw Invalid(at, "请填写 link / externalLink 或子菜单 children.");
        }
    }

    private static bool HasText(JsonObject item, string key) =>
        item[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text);

    private static BusinessException Invalid(string path, string reason) =>
        new(GeexExceptionType.ValidationFailed, message: $"菜单 {path} {reason}");
}
