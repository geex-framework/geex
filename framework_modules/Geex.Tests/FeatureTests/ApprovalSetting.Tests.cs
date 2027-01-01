using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.Settings;
using Geex.Extensions.Settings.Core;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class ApprovalSettingTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private const string Edit = """
        mutation($request: EditSettingRequest!) {
            editSetting(request: $request) { name value }
        }
        """;
    private const string SaveTags = "mutation($tags: [String!]!, $revision: String!) { saveApprovalFlowTags(tags: $tags, revision: $revision) }";
    private readonly string _tenant = "approval_settings_" + ObjectId.GenerateNewId();

    [Theory]
    [InlineData("ApprovalFlowsTags", "{}")]
    [InlineData("ApprovalFlowsTags", "null")]
    [InlineData("ApprovalFlowsTags", "[1]")]
    [InlineData("ApprovalFlowsTags", "[null]")]
    [InlineData("ApprovalFlowsTags", "[\"  \"]")]
    [InlineData("ApprovalFlowsTags", "[\"A\", \" A \"]")]
    [InlineData("ApprovalFlowsFlowSubmitConfig", "null")]
    [InlineData("ApprovalFlowsFlowSubmitConfig", "[]")]
    [InlineData("ApprovalFlowsFlowSubmitConfig", "\"{}\"")]
    [InlineData("ApprovalFlowsFlowSubmitConfig", """{" ":{"useFlow":true}}""")]
    [InlineData("ApprovalFlowsFlowSubmitConfig", """{"a":null}""")]
    [InlineData("ApprovalFlowsFlowSubmitConfig", """{"a":{}}""")]
    [InlineData("ApprovalFlowsFlowSubmitConfig", """{"a":{"useFlow":"true"}}""")]
    [InlineData("ApprovalFlowsFlowSubmitConfig", """{"a":{"useFlow":1}}""")]
    [InlineData("ApprovalFlowsFlowSubmitConfig", """{"a":{"useFlow":false,"defaultTag":1}}""")]
    public async Task Invalid_generic_edit_does_not_create_an_override(string name, string json)
    {
        using var client = TenantClient();
        var value = JsonNode.Parse(json);
        await AssertInvalid(client, Edit, new { request = new { name, scope = "Tenant", revision = "", value } }, "editSetting");
        Assert.Null(ReadOverride());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Specialized_edits_cannot_replace_settings_written_from_another_page(bool tags)
    {
        using var client = TenantClient();
        var definition = tags ? ApprovalFlowSettings.Tags : ApprovalFlowSettings.FlowSubmitConfig;
        var revision = await client.ReadWriteRevision(definition);
        Assert.Empty(revision);
        JsonNode value = tags ? new JsonArray("original") : JsonNode.Parse("""{"orders":{"useFlow":true}}""")!;
        var (saved, _) = await client.PostGqlRequest(Edit, new { request = new { name = definition.Name, scope = "Tenant", value, revision } });
        Assert.Null(saved["errors"]);
        var query = tags ? SaveTags : "mutation($revision:String!) { saveFlowConfig(value:\"{}\", revision:$revision) }";
        using var response = await client.PostAsJsonAsync("/graphql", new { query, variables = new { revision, tags = new[] { "new" } } });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("Conflict", body["errors"]![0]!["extensions"]!["code"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(value, ReadOverride()!.Value));
    }

    [Fact]
    public async Task Both_tag_mutations_return_the_stored_order_and_preserve_it_on_rejection()
    {
        using var client = TenantClient();
        var name = ApprovalFlowSettings.Tags.Name;
        var request = new { name, scope = "Tenant", revision = "", value = new[] { " B ", "A", "a" } };
        var (created, _) = await client.PostGqlRequest(Edit, new { request });
        Assert.Null(created["errors"]);
        Assert.True(JsonNode.DeepEquals(new JsonArray("B", "A", "a"), created["data"]!["editSetting"]!["value"]));
        Assert.True(JsonNode.DeepEquals(new JsonArray("B", "A", "a"), ReadOverride()!.Value));

        var (updated, _) = await client.PostGqlRequest(SaveTags, new { revision = await client.ReadWriteRevision(ApprovalFlowSettings.Tags), tags = new[] { " C ", "B" } });
        Assert.Null(updated["errors"]);
        var expected = new JsonArray("C", "B");
        Assert.True(JsonNode.DeepEquals(expected, updated["data"]!["saveApprovalFlowTags"]));
        var tags = new[] { " A", "A " };
        await AssertInvalid(client, SaveTags, new { revision = await client.ReadWriteRevision(ApprovalFlowSettings.Tags), tags }, "saveApprovalFlowTags");
        await AssertInvalid(client, Edit, new { request = new { name, scope = "Tenant", revision = await client.ReadWriteRevision(ApprovalFlowSettings.Tags), value = tags } }, "editSetting");
        var (read, _) = await client.PostGqlRequest("query { approvalFlowTags }");
        Assert.Null(read["errors"]);
        Assert.True(JsonNode.DeepEquals(expected, read["data"]!["approvalFlowTags"]));
        Assert.True(JsonNode.DeepEquals(expected, ReadOverride()!.Value));

        var (cleared, _) = await client.PostGqlRequest(SaveTags, new { revision = await client.ReadWriteRevision(ApprovalFlowSettings.Tags), tags = Array.Empty<string>() });
        Assert.Null(cleared["errors"]);
        Assert.Empty(ReadOverride()!.Value!.AsArray());
    }

    [Fact]
    public async Task Service_writes_normalized_snapshots_and_rejection_leaves_the_same_work_unit_usable()
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var settings = ScopedService.GetRequiredService<ISettingService>();
        Task<ISetting> Save(JsonNode value) =>
            settings.SetAsync(ApprovalFlowSettings.Tags, SettingScopeEnumeration.Tenant, _tenant, value);

        var error = await Assert.ThrowsAsync<BusinessException>(() => Save(new JsonObject()));
        Assert.Equal(GeexExceptionType.ValidationFailed.Value, error.ExceptionCode);
        await work.SaveChanges();
        Assert.Null(ReadOverride());

        var input = new JsonArray(" first ");
        var created = await Save(input);
        Assert.Equal(" first ", input[0]!.GetValue<string>());
        Assert.Equal("first", created.Value![0]!.GetValue<string>());
        await work.SaveChanges();
        Assert.Equal("first", ReadOverride()!.Value![0]!.GetValue<string>());

        var updated = await Save(new JsonArray(" second "));
        Assert.Equal(created.Id, updated.Id);
        var duplicate = await Assert.ThrowsAsync<BusinessException>(() => Save(new JsonArray("A", " A ")));
        Assert.Equal(GeexExceptionType.ValidationFailed.Value, duplicate.ExceptionCode);
        Assert.Equal("second", updated.Value![0]!.GetValue<string>());
        await work.SaveChanges();
        Assert.Equal("second", ReadOverride()!.Value![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Service_requires_the_stored_useFlow_key_even_for_case_insensitive_input()
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var settings = ScopedService.GetRequiredService<ISettingService>();
        var input = JsonNode.Parse("""{"a":{"UseFlow":true}}""", new JsonNodeOptions { PropertyNameCaseInsensitive = true });
        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            settings.SetAsync(ApprovalFlowSettings.FlowSubmitConfig, SettingScopeEnumeration.Tenant, _tenant, input));
        Assert.Equal(GeexExceptionType.ValidationFailed.Value, error.ExceptionCode);
        await ScopedService.GetRequiredService<IUnitOfWork>().SaveChanges();
        Assert.Null(ReadOverride());
    }

    [Fact]
    public async Task Generic_edit_preserves_module_fields_and_rejected_changes_keep_the_gate_enabled()
    {
        using var client = TenantClient();
        var name = ApprovalFlowSettings.FlowSubmitConfig.Name;
        var value = JsonNode.Parse("""{"a":{"useFlow":true,"defaultTag":null,"extra":2},"b":{"useFlow":false}}""");
        var (saved, _) = await client.PostGqlRequest(Edit, new { request = new { name, scope = "Tenant", revision = "", value } });
        Assert.Null(saved["errors"]);
        Assert.True(JsonNode.DeepEquals(value, saved["data"]!["editSetting"]!["value"]));
        var invalid = new { a = new { useFlow = "true" } };
        await AssertInvalid(client, Edit, new { request = new { name, scope = "Tenant", revision = await client.ReadWriteRevision(ApprovalFlowSettings.FlowSubmitConfig), value = invalid } }, "editSetting");
        Assert.True(JsonNode.DeepEquals(value, ReadOverride()!.Value));
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        Assert.True(await FlowSubmitGate.IsEnabled(work, "a"));
        Assert.False(await FlowSubmitGate.IsEnabled(work, "b"));
        var settings = ScopedService.GetRequiredService<ISettingService>();
        var error = await Assert.ThrowsAsync<BusinessException>(() => settings.SetAsync(
            ApprovalFlowSettings.FlowSubmitConfig, SettingScopeEnumeration.Tenant, _tenant, JsonNode.Parse("""{"a":{"useFlow":"true"}}""")));
        Assert.Equal(GeexExceptionType.ValidationFailed.Value, error.ExceptionCode);
        await work.SaveChanges();
        Assert.True(JsonNode.DeepEquals(value, ReadOverride()!.Value));
    }

    private HttpClient TenantClient()
    {
        var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", _tenant);
        return client;
    }

    private Setting? ReadOverride()
    {
        using var scope = RootService.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Setting>()
            .SingleOrDefault(item => item.Scope == SettingScopeEnumeration.Tenant && item.ScopedKey == _tenant);
    }

    private static async Task AssertInvalid(HttpClient client, string query, object variables, string field)
    {
        using var response = await client.PostAsJsonAsync("/graphql", new { query, variables });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, body);
        var error = Assert.Single(JsonNode.Parse(body)!["errors"]!.AsArray())!;
        Assert.Equal(field, error["path"]![0]!.GetValue<string>());
        Assert.Equal("VALIDATION_ERROR", error["extensions"]!["code"]!.GetValue<string>());
    }
}
