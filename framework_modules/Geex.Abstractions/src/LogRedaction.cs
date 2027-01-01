using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Geex;

internal static partial class LogRedaction
{
    internal const string Mask = "[REDACTED]";
    internal sealed record Payload(object Data, IReadOnlySet<string> SensitiveNames, IReadOnlyDictionary<string, string> Aliases);

    internal static bool IsSensitive(string name)
    {
        var key = name[(name.LastIndexOf('/') + 1)..].Replace("_", "").Replace("-", "").ToLowerInvariant();
        return key.Contains("password") || key.Contains("secret") || key.EndsWith("token") ||
            key.EndsWith("apikey") || key.EndsWith("privatekey") || key.EndsWith("connectionstring") ||
            key.EndsWith("terminalkey") || key.EndsWith("vendorkey") || key.EndsWith("phonenumber") || key.EndsWith("email") ||
            key is "pwd" or "passphrase" or "authorization" or "proxyauthorization" or "cookie" or "setcookie"
                or "captcha" or "captchacode" or "captchakey" or "captchacandidate" or "imagebase64"
                or "verificationcode" or "smscode" or "authcode" or "otp" or "pin" or "signature"
                or "emailaddress" or "mobilephone" or "credential" or "credentials" or "sessionid" or "useridentifier" or "cachekey";
    }

    internal static string Serialize(object? value, bool indent = false)
    {
        var payload = value as Payload;
        var json = (payload?.Data ?? value)?.ToJsonSafe();
        return Json(json, payload?.SensitiveNames, indent, payload?.Aliases);
    }

    internal static string Json(string? json, IReadOnlySet<string>? names = null, bool indent = false,
        IReadOnlyDictionary<string, string>? aliases = null)
    {
        if (json is null) return "null";
        try
        {
            var root = JsonNode.Parse(json);
            return Clean(root, names, aliases, "", isRoot: true)?.ToJsonString(indent ? Indented : Compact) ?? "null";
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            return JsonSerializer.Serialize(Mask);
        }
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions Compact = new();

    internal static bool IsLabel(string name) => name.ToLowerInvariant() is "name" or "key" or "type" or "claimtype";

    internal static bool IsValue(string name) => name.ToLowerInvariant() is "value" or "claimvalue";

    private static JsonNode? Clean(JsonNode? node, IReadOnlySet<string>? names, IReadOnlyDictionary<string, string>? aliases, string path, bool isRoot = false)
    {
        if (node is JsonObject obj)
        {
            string Field(string key) => aliases is { Count: > 0 } && aliases.TryGetValue(path + "/" + key, out var field) ? field : key;
            var sensitivePair = obj.Any(p => IsLabel(Field(p.Key)) && p.Value is JsonValue v &&
                v.TryGetValue<string>(out var label) && IsSensitive(label));
            var hasClaimType = obj.Any(p => Field(p.Key).Equals("claimType", StringComparison.OrdinalIgnoreCase));
            foreach (var (key, child) in obj.ToArray())
            {
                var field = Field(key);
                var childPath = aliases is not { Count: > 0 } || isRoot && key.Equals("data", StringComparison.OrdinalIgnoreCase)
                    ? "" : path + "/" + key;
                var replacement = IsSensitive(field) || names?.Contains(field) == true || names?.Contains(key) == true ||
                    sensitivePair && IsValue(field) ||
                    !hasClaimType && field.Equals("claimValue", StringComparison.OrdinalIgnoreCase)
                    ? JsonValue.Create(Mask) : Clean(child, names, aliases, childPath);
                if (!ReferenceEquals(child, replacement)) obj[key] = replacement;
            }
        }
        else if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count; ++i)
            {
                var replacement = Clean(array[i], names, aliases, path);
                if (!ReferenceEquals(array[i], replacement)) array[i] = replacement;
            }
        }
        else if (node is JsonValue scalar && scalar.TryGetValue<string>(out var text))
        {
            var result = Text(text);
            if (text != result) return JsonValue.Create(result);
        }
        return node;
    }

    [GeneratedRegex("""(?i)\b(?<name>[\w-]*(?:password[\w-]*|secret[\w-]*|token|api[_-]?key|private[_-]?key|connection[_-]?string|terminal[_-]?key|vendor[_-]?key|phone[_-]?number|email|pwd|passphrase|authorization|cookie|captcha(?:[_-]?(?:code|key|candidate))?|imageBase64|verification[_-]?code|sms[_-]?code|auth[_-]?code|otp|pin|signature|credentials?|session[_-]?id|userIdentifier|cacheKey))["']?\s*[:=]\s*(?<value>"(?:\\.|[^"\\])*"|'[^']*'|\[REDACTED\]|(?:bearer|basic|local)[ \t]+[^\s&,;]+|[^\s&;,)}\]]+)""", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Assignment();

    [GeneratedRegex("""(?i)\b(bearer|basic)\s+[a-z0-9_.~+/\-=]+|(?<=://)[^/\s@]+@""", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Credentials();

    [GeneratedRegex("""(?i)\b(?<prefix>(?:Set-)?Cookie[ \t]*:[ \t]*)[^\r\n]*""", RegexOptions.CultureInvariant, 100)]
    private static partial Regex CookieHeader();

    internal static string Text(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        try
        {
            var scrubbed = CookieHeader().Replace(text, "$1" + Mask);
            scrubbed = Credentials().Replace(scrubbed, Mask);
            return Assignment().Replace(scrubbed, m =>
            {
                if (!IsSensitive(m.Groups["name"].Value)) return m.Value;
                var value = m.Groups["value"];
                var mask = value.Value[0] == '"' ? "\"" + Mask + "\"" : Mask;
                return m.Value[..(value.Index - m.Index)] + mask;
            });
        }
        catch (RegexMatchTimeoutException)
        {
            return Mask;
        }
    }
}
