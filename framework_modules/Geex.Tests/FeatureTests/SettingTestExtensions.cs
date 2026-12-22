using Geex.Extensions.Settings;

namespace Geex.Tests.FeatureTests;

internal static class SettingTestExtensions
{
    internal static async Task<string> ReadOverrideRevision(this IUnitOfWork work, SettingDefinition name,
        SettingScopeEnumeration scope, string? key = null)
    {
        var row = await work.GetSettingService()!.GetSetting(name, scope, key);
        return row.Scope == scope ? row.OverrideRevision : "";
    }

    internal static async Task<string> ReadWriteRevision(this HttpClient client, SettingDefinition definition)
    {
        const string query = """
            query($name: SettingDefinition!) {
                settings(request: { settingDefinitions: [$name] }) { items { writeTarget { revision } } }
            }
            """;
        var (data, _) = await client.PostGqlRequest(query, new { name = definition.Name });
        Assert.Null(data["errors"]);
        var row = Assert.Single(data["data"]!["settings"]!["items"]!.AsArray())!;
        return row["writeTarget"]!["revision"]!.GetValue<string>();
    }
}
