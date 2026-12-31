using System.Text.Json.Nodes;
using Geex.Common;
using Geex.Extensions.Settings;

namespace Geex.Tests.FeatureTests;

public sealed class TestMenuSettings : SettingDefinition
{
    public static TestMenuSettings Menu { get; } = new();

    private TestMenuSettings() : base("AppAppMenu", [SettingScopeEnumeration.Global], valueFormat: SettingValueFormat.JsonArray) { }

    public override Task<JsonNode?> ValidateAndNormalizeAsync(JsonNode? value, IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        AdminMenuSetting.Validate(value);
        return Task.FromResult(value);
    }
}

[Collection(nameof(TestsCollection))]
public sealed class AdminMenuApiTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Fact]
    public async Task InvalidSubmenuPreservesThePublishedMenuAndTheEditorsRevision()
    {
        using var editor = SuperAdminClient;
        var original = JsonNode.Parse("""[{"text":"设置","link":"/settings","group":false}]""");
        var corrected = JsonNode.Parse("""
            [{"text":"管理","children":[{"i18n":"menu.users","link":"/users"},{"text":"帮助","externalLink":"https://example.org/help"}]}]
            """);
        var initial = await editor.ReadWriteRevision(TestMenuSettings.Menu);
        Assert.Null((await Save(initial, original))["errors"]);
        var revision = await editor.ReadWriteRevision(TestMenuSettings.Menu);
        Assert.NotEqual(initial, revision);

        var rejected = await Save(revision, JsonNode.Parse("""[{"text":"管理","children":[{"text":"用户"}]}]"""));
        var error = Assert.Single(rejected["errors"]!.AsArray())!;
        Assert.Equal("VALIDATION_ERROR", (string?)error["extensions"]!["code"]);
        Assert.Contains("value[0].children[0]", error["message"]!.GetValue<string>());
        var preserved = await editor.ReadWriteRevision(TestMenuSettings.Menu);
        Assert.Equal(revision, preserved);
        var unchanged = await PublishedMenu();
        Assert.True(JsonNode.DeepEquals(original, unchanged));

        Assert.Null((await Save(revision, corrected))["errors"]);
        var published = await PublishedMenu();
        Assert.True(JsonNode.DeepEquals(corrected, published));
        var updated = await editor.ReadWriteRevision(TestMenuSettings.Menu);
        Assert.NotEqual(revision, updated);
        Assert.Null((await Save(updated, null))["errors"]);
        var reset = await PublishedMenu();
        Assert.Null(reset);
        await TestExtensions.WriteBusinessEvidence(nameof(InvalidSubmenuPreservesThePublishedMenuAndTheEditorsRevision),
            new { original, revision, rejection = error["message"], preserved, unchanged, updated, published, reset });

        async Task<JsonNode> Save(string reviewed, JsonNode? value)
        {
            var (result, _) = await editor.PostGqlRequest("""
                mutation($request: EditSettingRequest!) { editSetting(request: $request) { name } }
                """, new { request = new { name = TestMenuSettings.Menu.Name, scope = "Global", revision = reviewed, value } },
                ignoreError: true);
            return result;
        }

        async Task<JsonNode?> PublishedMenu()
        {
            using var reader = SuperAdminClient;
            var (result, _) = await reader.PostGqlRequest("query { activeSettings { name value } }");
            Assert.Null(result["errors"]);
            return result["data"]!["activeSettings"]!.AsArray()
                .Single(row => (string?)row!["name"] == TestMenuSettings.Menu.Name)!["value"];
        }
    }
}
