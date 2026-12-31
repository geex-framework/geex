using System.Text.Json.Nodes;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging.ClientNotification;
using Geex.Extensions.Payments;
using HotChocolate.Subscriptions;
using Geex.Extensions.Settings;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class SettingsManagementTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static readonly SettingDefinition Definition = ConsistencySettings.Mode;
    private readonly string _tenant = "settings_" + ObjectId.GenerateNewId();

    [Fact]
    public async Task Host_editor_reads_the_target_tenant_revision_without_switching_or_inheriting_personal_settings()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var user = work.Create(new CreateUserRequest { Username = "settings_" + ObjectId.GenerateNewId(), Password = "Local-test-1" });
        await work.SaveChanges();
        var service = ScopedService.GetRequiredService<ISettingService>();
        await service.SetAsync(Definition, SettingScopeEnumeration.Global, null, "global");
        await service.SetAsync(Definition, SettingScopeEnumeration.User, user.Id, "personal");
        await work.SaveChanges();
        using var editor = UserClient(user.Username);
        const string read = """
            query($tenant: String!) {
                settings(request: {tenantCode: $tenant}, take: 100) {
                    items { name value scope scopedKey writeTarget { scope scopedKey revision } restoreRevision }
                }
                activeSettings { name value }
            }
            """;
        var (denied, _) = await editor.PostGqlRequest(read, new { tenant = _tenant }, ignoreError: true);
        Assert.NotNull(denied["errors"]);
        await SaveUserPermissions(user.Id, SettingsPermission.Edit);

        var before = await Read("global");
        Assert.Equal("", before["writeTarget"]!["revision"]!.GetValue<string>());
        Assert.Null(before["restoreRevision"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var receiver = ScopedService.GetRequiredService<ITopicEventReceiver>();
        var topic = "OnDataChange:" + _tenant;
        await using var subscription = await receiver.SubscribeAsync<ClientNotifyEnvelope>(topic, token);
        await using var events = subscription.ReadEventsAsync().GetAsyncEnumerator(token);
        await Edit(before, "first");
        var first = await Read("first");
        await Edit(first, "second");
        var second = await Read("second");
        var (other, _) = await editor.PostGqlRequest(read, new { tenant = _tenant + "_other" });
        var separate = other["data"]!["settings"]!["items"]!.AsArray()
            .Single(x => x!["name"]!.GetValue<string>() == Definition.Name)!;
        Assert.Equal("global", separate["value"]!.GetValue<string>());
        Assert.Equal("", separate["writeTarget"]!["revision"]!.GetValue<string>());
        Assert.Null(separate["restoreRevision"]);
        Assert.NotEqual(first["restoreRevision"]!.GetValue<string>(), second["restoreRevision"]!.GetValue<string>());
        const string restore = """
            mutation($tenant: String!, $name: SettingDefinition!, $revision: String!) {
                restoreTenantSettingInheritance(tenantCode: $tenant, name: $name, revision: $revision)
            }
            """;
        var (conflict, _) = await editor.PostGqlRequest(restore,
            new { tenant = _tenant, name = Definition.Name, revision = first["restoreRevision"]!.GetValue<string>() }, ignoreError: true);
        Assert.NotNull(conflict["errors"]);
        var (restored, _) = await editor.PostGqlRequest(restore,
            new { tenant = _tenant, name = Definition.Name, revision = second["restoreRevision"]!.GetValue<string>() });
        Assert.True(restored["data"]!["restoreTenantSettingInheritance"]!.GetValue<bool>());
        Assert.Null((await Read("global"))["restoreRevision"]);

        var end = new DataChangeClientNotify(DataChangeType.FromValue("EndOfChanges"));
        await ScopedService.GetRequiredService<ITopicEventSender>().SendAsync(topic, ClientNotifyEnvelope.From(end), token);
        var changes = new List<string>();
        while (await events.MoveNextAsync() && events.Current.EventId != end.EventId)
            changes.Add(events.Current.Value);
        Assert.Equal(["Setting", "Setting", "Setting"], changes);

        async Task<JsonNode> Read(string expected)
        {
            var (response, _) = await editor.PostGqlRequest(read, new { tenant = _tenant });
            var data = response["data"]!;
            var rows = data["settings"]!["items"]!.AsArray();
            Assert.DoesNotContain(rows, x => x!["name"]!.GetValue<string>() == PaymentsSettings.TerminalKey.Name);
            Assert.All(rows, x => Assert.Equal("Tenant", x!["writeTarget"]!["scope"]!.GetValue<string>()));
            var row = rows.Single(x => x!["name"]!.GetValue<string>() == Definition.Name)!;
            Assert.Equal(expected, row["value"]!.GetValue<string>());
            Assert.Equal(_tenant, row["writeTarget"]!["scopedKey"]!.GetValue<string>());
            if (expected != "global")
            {
                Assert.Equal(_tenant, row["scopedKey"]!.GetValue<string>());
                Assert.NotEmpty(row["restoreRevision"]!.GetValue<string>());
                Assert.Equal(row["restoreRevision"]!.GetValue<string>(), row["writeTarget"]!["revision"]!.GetValue<string>());
            }
            Assert.Equal("personal", data["activeSettings"]!.AsArray()
                .Single(x => x!["name"]!.GetValue<string>() == Definition.Name)!["value"]!.GetValue<string>());
            return row;
        }

        async Task Edit(JsonNode snapshot, string value)
        {
            var target = snapshot["writeTarget"]!;
            var (result, _) = await editor.PostGqlRequest("""
                mutation($request: EditSettingRequest!) { editSetting(request: $request) { value } }
                """, new { request = new { name = Definition.Name, scope = "Tenant", scopedKey = _tenant,
                    revision = target["revision"]!.GetValue<string>(), value } });
            Assert.Equal(value, result["data"]!["editSetting"]!["value"]!.GetValue<string>());
        }
    }

    [Theory]
    [InlineData("User", "target")]
    [InlineData("Global", "target")]
    [InlineData("Tenant", " ")]
    [InlineData("Tenant", "other", "current")]
    public async Task Managed_tenant_read_rejects_invalid_scope_or_tenant(string scope, string tenantCode, string? current = null)
    {
        using var client = SuperAdminClient;
        if (current != null) client.DefaultRequestHeaders.Add("__tenant", current);
        var (response, _) = await client.PostGqlRequest("""
            query($request: GetSettingsRequest!) { settings(request: $request) { items { name } } }
            """, new { request = new { scope, tenantCode } }, ignoreError: true);
        Assert.NotNull(response["errors"]);
    }
}
