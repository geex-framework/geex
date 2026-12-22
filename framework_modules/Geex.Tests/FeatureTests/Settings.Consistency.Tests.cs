using System.Text.Json.Nodes;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Sms;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Providers.Shouqianba;
using Geex.Extensions.Settings;
using Geex.Extensions.Settings.Core;
using Geex.Extensions.Settings.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using StackExchange.Redis.Extensions.Core.Abstractions;
using static Geex.Extensions.Settings.SettingScopeEnumeration;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class SettingsConsistencyTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static readonly SettingDefinition Definition = ConsistencySettings.Mode;
    private readonly string _tenant = "settings_" + ObjectId.GenerateNewId();
    private readonly string _user = ObjectId.GenerateNewId().ToString();

    [Fact]
    public async Task First_tenant_setup_lists_unset_public_fields_without_activating_them()
    {
        using var tenant = SuperAdminClient;
        tenant.DefaultRequestHeaders.Add("__tenant", _tenant);
        const string query = """
            query {
                settings(request: {}, take: 50) { items { name scope scopedKey value isSet writeTarget { scope revision } } }
                activeSettings { name }
            }
            """;
        var (response, _) = await tenant.PostGqlRequest(query);
        Assert.Null(response["errors"]);
        var data = response["data"]!;
        var rows = data["settings"]!["items"]!.AsArray().ToDictionary(x => x!["name"]!.GetValue<string>());
        Assert.DoesNotContain(PaymentsSettings.TerminalKey.Name, rows.Keys);
        Assert.DoesNotContain(PaymentsSettings.TerminalSn.Name,
            data["activeSettings"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()));
        Assert.Contains(PaymentsSettings.TerminalSn.Name, rows.Keys);
        var item = rows[PaymentsSettings.TerminalSn.Name]!;
        Assert.Equal(Tenant.Name, item["scope"]!.GetValue<string>());
        Assert.Equal(_tenant, item["scopedKey"]!.GetValue<string>());
        Assert.Null(item["value"]);
        Assert.False(item["isSet"]!.GetValue<bool>());
        Assert.Equal(Tenant.Name, item["writeTarget"]!["scope"]!.GetValue<string>());
        Assert.Equal("", item["writeTarget"]!["revision"]!.GetValue<string>());

        var (saved, _) = await tenant.PostGqlRequest("""
            mutation {
                editSetting(request: { name: PaymentsTerminalSn, scope: Tenant, revision: "", value: null }) { id }
            }
            """);
        Assert.Null(saved["errors"]);
        var (again, _) = await tenant.PostGqlRequest(query);
        var configured = again["data"]!["settings"]!["items"]!.AsArray()
            .Single(row => row!["name"]!.GetValue<string>() == PaymentsSettings.TerminalSn.Name)!;
        Assert.True(configured["isSet"]!.GetValue<bool>());
        Assert.Null(configured["value"]);
        Assert.NotEmpty(configured["writeTarget"]!["revision"]!.GetValue<string>());
        Assert.Contains(again["data"]!["activeSettings"]!.AsArray(), row => row!["name"]!.GetValue<string>() == PaymentsSettings.TerminalSn.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Old_management_page_cannot_replace_or_restore_a_newer_tenant_value(bool restore)
    {
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", _tenant);
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var settings = work.GetSettingService()!;
        await settings.SetAsync(Definition, Tenant, _tenant, "original");
        await work.SaveChanges();
        var name = Definition.Name;
        const string read = """
            query($name: SettingDefinition!) {
                settings(request: {}, filter: { name: { eq: $name } }) { items { name value writeTarget { revision } restoreRevision } }
            }
            """;
        var (opened, _) = await client.PostGqlRequest(read, new { name });
        var item = Assert.Single(opened["data"]!["settings"]!["items"]!.AsArray())!;
        Assert.Equal("original", item["value"]!.GetValue<string>());
        await settings.SetAsync(Definition, Tenant, _tenant, "other");
        await work.SaveChanges();
        var revision = item["writeTarget"]!["revision"]!.GetValue<string>();
        Assert.NotEmpty(revision);
        Assert.Equal(revision, item["restoreRevision"]!.GetValue<string>());
        var command = restore
            ? "mutation($name: SettingDefinition!, $revision: String!) { restoreTenantSettingInheritance(name: $name, revision: $revision) }"
            : """mutation($name: SettingDefinition!, $revision: String!) { editSetting(request: { name: $name, scope: Tenant, revision: $revision, value: "stale" }) { name } }""";
        var (result, _) = await client.PostGqlRequest(command, new { name, revision }, ignoreError: true);
        await AssertInNewScope("other");
        Assert.Equal("Conflict", result["errors"]![0]!["extensions"]!["code"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(nameof(Global))]
    [InlineData(nameof(Tenant))]
    [InlineData(nameof(User))]
    public async Task Concurrent_first_overrides_preserve_only_the_first_commit(string level)
    {
        var scope = SettingScopeEnumeration.List.Single(item => item.Name == level);
        var key = scope == Global ? null : scope == Tenant ? _tenant : _user;
        var definition = ConsistencySettings.FirstWrite;
        var tenantCode = scope == Tenant ? _tenant : null;
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(tenantCode);
        using var other = RootService.CreateScope();
        using var sameTenant = other.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantCode);
        var first = ScopedService.GetRequiredService<IUnitOfWork>();
        var second = other.ServiceProvider.GetRequiredService<IUnitOfWork>();

        // 两次查找都先于首次提交, 让两个工作单元各自挂接一条新记录.
        var winner = await first.GetSettingService()!.SetAsync(definition, scope, key, null);
        var competing = await second.GetSettingService()!.SetAsync(definition, scope, key, "second");
        Assert.NotEqual(winner.Id, competing.Id);
        await first.SaveChanges();
        var conflict = await Assert.ThrowsAsync<MongoWriteException>(() => second.SaveChanges());
        Assert.Equal(ServerErrorCategory.DuplicateKey, conflict.WriteError.Category);

        using var reader = RootService.CreateScope();
        var stored = reader.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Setting>()
            .Single(item => item.Name == definition && item.Scope == scope && item.ScopedKey == key);
        Assert.Equal(winner.Id, stored.Id);
        Assert.Null(stored.Value);
    }

    [Fact]
    public async Task Overrides_are_independent_across_names_scopes_and_keys()
    {
        var settings = ScopedService.GetRequiredService<ISettingService>();
        using (ScopedService.GetRequiredService<ICurrentTenant>().Change(_user))
        {
            await settings.SetAsync(Definition, Tenant, null, "shared");
            await settings.SetAsync(ConsistencySettings.Profile, Tenant, _user, "profile");
            await settings.SetAsync(Definition, User, _user, "personal");
        }
        using (ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant))
            await settings.SetAsync(Definition, Tenant, _tenant, "other");
        await ScopedService.GetRequiredService<IUnitOfWork>().SaveChanges();

        using var reader = RootService.CreateScope();
        var saved = reader.ServiceProvider.GetRequiredService<ISettingService>();
        Assert.Equal("shared", (await saved.GetSetting(Definition, Tenant, _user)).Value!.GetValue<string>());
        Assert.Equal("profile", (await saved.GetSetting(ConsistencySettings.Profile, Tenant, _user)).Value!.GetValue<string>());
        Assert.Equal("personal", (await saved.GetSetting(Definition, User, _user)).Value!.GetValue<string>());
        Assert.Equal("other", (await saved.GetSetting(Definition, Tenant, _tenant)).Value!.GetValue<string>());
    }

    [Fact]
    public async Task Retired_setting_is_ignored_before_materialization_and_preserved_in_storage()
    {
        var db = ScopedService.GetRequiredService<IUnitOfWork>().DbContext;
        var collection = db.Collection<Setting>();
        var raw = collection.Database.GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName);
        var document = new BsonDocument { ["_t"] = nameof(Setting), ["Scope"] = Global.Value, ["Value"] = "old" };
        var field = BsonClassMap.LookupClassMap(typeof(Setting)).GetMemberMap(nameof(Setting.Name)).ElementName;
        document["_id"] = ObjectId.GenerateNewId();
        var filter = Builders<BsonDocument>.Filter.Eq("_id", document["_id"]);
        document[field] = "Retired" + document["_id"];
        await raw.InsertOneAsync(document);
        try
        {
            var stored = await raw.Find(filter).SingleAsync();
            var settings = ScopedService.GetRequiredService<ISettingService>();
            foreach (var list in new[] { await settings.GetActiveSettings(), await settings.GetGlobalSettings() })
            {
                Assert.Contains(list, item => item.Name == ConsistencySettings.Profile);
                Assert.DoesNotContain(list, item => item.Name.Value == document[field].AsString);
            }
            Assert.Equal(stored, await raw.Find(filter).SingleAsync());
        }
        finally
        {
            await raw.DeleteOneAsync(filter);
        }
    }

    [Fact]
    public async Task Single_and_list_reads_ignore_a_stale_tenant_value_after_commit()
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var settings = ScopedService.GetRequiredService<ISettingService>();
        await settings.SetAsync(Definition, Tenant, _tenant, "current");
        await ScopedService.GetRequiredService<IUnitOfWork>().SaveChanges();

        await WithStaleTenantKey(async service =>
        {
            await AssertEffective(service, Tenant, "current");
            Assert.Equal("current", (await service.GetTenantSettings()).Single(x => x.Name == Definition).Value!.GetValue<string>());
        });
    }

    [Fact]
    public async Task Restoring_inheritance_ignores_an_orphaned_tenant_key_even_before_the_first_list_read()
    {
        var settings = ScopedService.GetRequiredService<ISettingService>();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        await settings.SetAsync(Definition, Global, null, "inherited");
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        await settings.SetAsync(Definition, Tenant, _tenant, "override");
        await work.SaveChanges();
        await settings.RestoreTenantInheritanceAsync(Definition, _tenant);
        await AssertEffective(settings, Global, "inherited");
        await work.SaveChanges();

        await WithStaleTenantKey(async service =>
        {
            await AssertEffective(service, Global, "inherited");
            Assert.DoesNotContain(await service.GetTenantSettings(), x => x.Name == Definition);
        });
    }

    [Fact]
    public async Task Explicit_scopes_use_the_requested_identity_and_never_a_higher_priority_override()
    {
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(_user);
        var settings = ScopedService.GetRequiredService<ISettingService>();
        await settings.SetAsync(Definition, Global, null, "system");
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        await settings.SetAsync(Definition, Tenant, _tenant, "shared");
        await settings.SetAsync(Definition, User, _user, "personal");
        await ScopedService.GetRequiredService<IUnitOfWork>().SaveChanges();
        await AssertEffective(settings, User, "personal");
        Assert.Equal("shared", (await settings.GetSetting(Definition, Tenant, _tenant)).Value!.GetValue<string>());
        Assert.Equal("system", (await settings.GetSetting(Definition, Global)).Value!.GetValue<string>());
        Assert.Equal("shared", (await settings.GetSetting(Definition, User, ObjectId.GenerateNewId().ToString())).Value!.GetValue<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Saving_an_override_inside_an_outer_transaction_keeps_other_requests_isolated(bool commit)
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var settings = work.GetSettingService()!;
        await settings.SetAsync(Definition, Tenant, _tenant, "original");
        await work.SaveChanges();

        _ = work.StartExplicitTransaction();
        await settings.SetAsync(Definition, Tenant, _tenant, "pending");
        await AssertEffective(settings, Tenant, "pending");
        await work.SaveChanges();
        await AssertEffective(settings, Tenant, "pending");
        await AssertInNewScope("original");
        if (commit) await work.CommitExplicitTransaction();
        else await work.DbContext.AbortTransactionAsync();
        await AssertInNewScope(commit ? "pending" : "original");
    }

    [Fact]
    public async Task Restoring_from_graphql_removes_only_the_tenant_override_and_reloads_the_inherited_value()
    {
        using var admin = SuperAdminClient;
        using var tenant = SuperAdminClient;
        tenant.DefaultRequestHeaders.Add("__tenant", _tenant);
        const string edit = """
            mutation($request: EditSettingRequest!) {
                editSetting(request: $request) { name scope value }
            }
            """;
        const string read = """
            query($name: SettingDefinition!) {
                settings(request: {}, filter: { name: { eq: $name } }) {
                    items { name scope scopedKey value restoreRevision }
                }
                activeSettings { name scope scopedKey value }
            }
            """;
        const string restore = """
            mutation($name: SettingDefinition!, $revision: String!) { restoreTenantSettingInheritance(name: $name, revision: $revision) }
            """;
        var name = Definition.Name;
        var (global, _) = await admin.PostGqlRequest(edit, new { request = new { name, scope = "Global", revision = await admin.ReadWriteRevision(Definition), value = "inherited" } });
        Assert.Null(global["errors"]);
        Assert.Equal("inherited", global["data"]!["editSetting"]!["value"]!.GetValue<string>());
        var (saved, _) = await tenant.PostGqlRequest(edit, new { request = new { name, scope = "Tenant", revision = "", value = "local" } });
        Assert.Null(saved["errors"]);
        Assert.Equal("local", saved["data"]!["editSetting"]!["value"]!.GetValue<string>());
        await VerifyApi("Tenant", "local", true);
        var (restored, _) = await tenant.PostGqlRequest(restore, new { name, revision = await tenant.ReadWriteRevision(Definition) });
        Assert.Null(restored["errors"]);
        Assert.True(restored["data"]!["restoreTenantSettingInheritance"]!.GetValue<bool>());
        await VerifyApi("Global", "inherited", false);
        using var reader = RootService.CreateScope();
        Assert.Empty(reader.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Setting>()
            .Where(item => item.Name == Definition && item.Scope == Tenant && item.ScopedKey == _tenant));

        async Task VerifyApi(string scope, string expected, bool canRestore)
        {
            var (response, _) = await tenant.PostGqlRequest(read, new { name });
            Assert.Null(response["errors"]);
            var detail = Assert.Single(response["data"]!["settings"]!["items"]!.AsArray())!;
            Assert.Equal(canRestore, detail["restoreRevision"] != null);
            var active = response["data"]!["activeSettings"]!.AsArray().Single(item => item!["name"]!.GetValue<string>() == name)!;
            foreach (var row in new[] { detail, active })
            {
                Assert.Equal(scope, row["scope"]!.GetValue<string>());
                Assert.Equal(expected, row["value"]!.GetValue<string>());
                Assert.Equal(canRestore ? _tenant : null, row["scopedKey"]?.GetValue<string>());
            }
        }
    }

    [Fact]
    public async Task Restore_and_reapply_in_the_same_work_unit_replaces_the_override_once()
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        Assert.True(work.DbContext.SupportTransaction);
        var settings = work.GetSettingService()!;
        await settings.SetAsync(Definition, Tenant, _tenant, "first");
        await work.SaveChanges();
        await settings.RestoreTenantInheritanceAsync(Definition, _tenant);
        await settings.SetAsync(Definition, Tenant, _tenant, "again");
        await settings.SetAsync(Definition, Tenant, _tenant, "updated");
        await AssertEffective(settings, Tenant, "updated");
        await work.SaveChanges();
        await AssertInNewScope("updated");
        using var reader = RootService.CreateScope();
        var stored = reader.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Setting>()
            .Single(item => item.Name == Definition && item.Scope == Tenant && item.ScopedKey == _tenant);
        Assert.Equal("updated", stored.Value!.GetValue<string>());
    }

    [Fact]
    public async Task Invalid_or_unscoped_personal_overrides_leave_no_records()
    {
        var settings = ScopedService.GetRequiredService<ISettingService>();
        await Assert.ThrowsAsync<BusinessException>(() => settings.SetAsync(Definition, User, null, "missing"));
        await Assert.ThrowsAsync<BusinessException>(() => settings.SetAsync(TestModuleSettings.GlobalSetting, User, _user, "invalid"));
        await ScopedService.GetRequiredService<IUnitOfWork>().SaveChanges();
        using var reader = RootService.CreateScope();
        var rows = reader.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Setting>();
        Assert.Empty(rows.Where(item => item.Scope == User &&
            (item.Name == Definition && item.ScopedKey == null ||
             item.Name == TestModuleSettings.GlobalSetting && item.ScopedKey == _user)));
    }

    [Theory]
    [InlineData("{\"enabled\":true}")]
    [InlineData("[1,2]")]
    public async Task JsonLikeTextIsSavedAsText(string value)
    {
        using var tenant = SuperAdminClient;
        tenant.DefaultRequestHeaders.Add("__tenant", _tenant);
        const string edit = """
            mutation($request: EditSettingRequest!) {
                editSetting(request: $request) { name scope value }
            }
            """;

        var (saved, _) = await tenant.PostGqlRequest(edit, new { request = new { name = Definition.Name, scope = "Tenant", revision = "", value } });
        Assert.Null(saved["errors"]);
        Assert.Equal(value, saved["data"]!["editSetting"]!["value"]!.GetValue<string>());
        await AssertInNewScope(value);
    }

    [Fact]
    public async Task Editing_input_or_returned_json_does_not_change_tracked_or_stored_values()
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var service = ScopedService.GetRequiredService<ISettingService>();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var definition = ConsistencySettings.Profile;
        definition.DefaultValue!["theme"] = "modified";
        Assert.Equal("light", (await service.GetSetting(definition)).Value!["theme"]!.GetValue<string>());

        foreach (var theme in new[] { "dark", "light" })
        {
            var input = new JsonObject { ["options"] = new JsonObject { ["theme"] = theme } };
            var setting = await service.SetAsync(definition, Tenant, _tenant, input);
            input["options"]!["theme"] = "edited input";
            setting.Value!["options"]!["theme"] = "edited response";
            Assert.Equal(theme, setting.Value!["options"]!["theme"]!.GetValue<string>());
            await work.SaveChanges();

            using var reader = RootService.CreateScope();
            using var context = reader.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(_tenant);
            var stored = await reader.ServiceProvider.GetRequiredService<ISettingService>().GetSetting(definition);
            Assert.Equal(theme, stored.Value!["options"]!["theme"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task Default_json_is_detached_and_explicit_null_is_an_override()
    {
        var service = ScopedService.GetRequiredService<ISettingService>();
        var setting = ConsistencySettings.Profile;
        var response = await service.GetSetting(setting);
        response.Value!["theme"] = "modified in memory";
        var defaults = (await service.GetActiveSettings()).Single(item => item.Name == setting);
        Assert.Equal("light", defaults.Value!["theme"]!.GetValue<string>());
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        await service.SetAsync(setting, Tenant, _tenant, null);
        await ScopedService.GetRequiredService<IUnitOfWork>().SaveChanges();
        using var reader = RootService.CreateScope();
        using var context = reader.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var reloaded = reader.ServiceProvider.GetRequiredService<ISettingService>();
        var single = await reloaded.GetSetting(setting);
        Assert.Equal(Tenant, single.Scope);
        Assert.Null(single.Value);
        Assert.Null((await reloaded.GetActiveSettings()).Single(item => item.Name == setting).Value);
    }

    [Fact]
    public async Task Tenant_consumers_resolve_stored_values_while_graphql_omits_hidden_fields()
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var settings = ScopedService.GetRequiredService<ISettingService>();
        await settings.SetAsync(PaymentsSettings.TerminalSn, Tenant, _tenant, "sample-serial");
        await settings.SetAsync(PaymentsSettings.TerminalKey, Tenant, _tenant, "sample-terminal");
        await settings.SetAsync(MessagingSettings.SmsSecretId, Tenant, _tenant, "sample-id");
        await settings.SetAsync(MessagingSettings.SmsSecretKey, Tenant, _tenant, "sample-sms");
        await settings.SetAsync(MessagingSettings.SmsSdkAppId, Tenant, _tenant, "sample-app");
        await settings.SetAsync(MessagingSettings.SmsSignName, Tenant, _tenant, "sample-sign");
        await settings.SetAsync(MessagingSettings.SmsTemplateId, Tenant, _tenant, "sample-template");
        await ScopedService.GetRequiredService<IUnitOfWork>().SaveChanges();

        using var reader = RootService.CreateScope();
        var current = reader.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var payment = reader.ServiceProvider.GetRequiredService<ShouqianbaCredentialsProvider>();
        var sms = reader.ServiceProvider.GetRequiredService<TencentCloudSmsCredentialsProvider>();
        using (current.Change(_tenant))
        {
            Assert.Equal("sample-terminal", (await payment.GetCredentialsAsync()).TerminalKey);
            Assert.Equal("sample-sms", (await sms.GetCredentialsAsync()).SecretKey);
        }
        using (current.Change("other_" + _tenant))
        {
            await Assert.ThrowsAsync<BusinessException>(() => payment.GetCredentialsAsync());
            await Assert.ThrowsAsync<BusinessException>(() => sms.GetCredentialsAsync());
        }

        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", _tenant);
        const string query = """
            query {
                activeSettings { name }
                settings(request: { scope: Tenant }, take: 50) { items { name } }
            }
            """;
        var (response, _) = await client.PostGqlRequest(query);
        Assert.Null(response["errors"]);
        var data = response["data"]!;
        foreach (var rows in new[] { data["activeSettings"]!.AsArray(), data["settings"]!["items"]!.AsArray() })
        {
            var names = rows.Select(row => row!["name"]!.GetValue<string>()).ToArray();
            Assert.Contains(PaymentsSettings.TerminalSn.Name, names);
            Assert.Contains(MessagingSettings.SmsSignName.Name, names);
            Assert.DoesNotContain(PaymentsSettings.TerminalKey.Name, names);
            Assert.DoesNotContain(MessagingSettings.SmsSecretKey.Name, names);
        }
    }

    [Fact]
    public async Task An_unversioned_override_is_distinct_from_absence_and_cannot_be_replayed_after_recreation()
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var saved = await work.GetSettingService()!.SetAsync(Definition, Tenant, null, "old");
        await work.SaveChanges();
        var collection = work.DbContext.Collection<Setting>();
        var legacy = await collection.UpdateOneAsync(item => item.Id == saved.Id, Builders<Setting>.Update.Unset(item => item.Revision));
        Assert.Equal(1, legacy.ModifiedCount);

        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", _tenant);
        var revision = await client.ReadWriteRevision(Definition);
        Assert.NotEmpty(revision);
        var name = Definition.Name;
        const string edit = """
            mutation($request: EditSettingRequest!) { editSetting(request: $request) { name } }
            """;
        object Update(string token, string value) => new { request = new { name, scope = "Tenant", revision = token, value } };
        var (updated, _) = await client.PostGqlRequest(edit, Update(revision, "new"));
        Assert.Null(updated["errors"]);
        var after = await client.ReadWriteRevision(Definition);
        Assert.NotEmpty(after);
        Assert.NotEqual(revision, after);
        var (restored, _) = await client.PostGqlRequest("""
            mutation($name: SettingDefinition!, $revision: String!) {
                restoreTenantSettingInheritance(name: $name, revision: $revision)
            }
            """, new { name, revision = after });
        Assert.Null(restored["errors"]);
        var (recreated, _) = await client.PostGqlRequest(edit, Update("", "recreated"));
        Assert.Null(recreated["errors"]);
        foreach (var stale in new[] { revision, after })
        {
            var (rejected, _) = await client.PostGqlRequest(edit, Update(stale, "stale"), ignoreError: true);
            Assert.Equal("Conflict", rejected["errors"]![0]!["extensions"]!["code"]!.GetValue<string>());
        }
        await AssertInNewScope("recreated");
    }

    [Fact]
    public async Task Personal_edit_and_tenant_restore_use_different_revisions_from_the_same_snapshot()
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        using var actor = ScopedService.GetRequiredService<ICurrentUser>().Change(_user);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var service = work.GetSettingService()!;
        var shared = await service.SetAsync(Definition, Tenant, _tenant, "team");
        var mine = await service.SetAsync(Definition, User, _user, "personal");
        await work.SaveChanges();
        var list = await work.Request(new GetSettingsRequest());
        var detail = list.Single(row => row.Name == Definition);
        Assert.Equal(User, detail.Scope);
        Assert.Equal(User, detail.WriteTarget!.Scope);
        Assert.Equal(_user, detail.WriteTarget.ScopedKey);
        Assert.Equal(mine.OverrideRevision, detail.WriteTarget.Revision);
        Assert.Equal(shared.OverrideRevision, detail.RestoreRevision);
        Assert.NotEqual(detail.RestoreRevision, detail.WriteTarget.Revision);
    }

    [Fact]
    public async Task Disabling_transactions_rejects_initial_setting_before_it_is_stored()
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        work.DbContext.SupportTransaction = false;
        await work.GetSettingService()!.SetAsync(Definition, Tenant, null, "new", "");
        await Assert.ThrowsAsync<InvalidOperationException>(() => work.SaveChanges());
        using var reader = RootService.CreateScope();
        Assert.Empty(reader.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Setting>()
            .Where(item => item.Name == Definition && item.Scope == Tenant && item.ScopedKey == _tenant));
    }

    [Fact]
    public async Task Disabling_transactions_rejects_setting_writes_before_deleting_or_modifying_the_override()
    {
        using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var settings = work.GetSettingService()!;
        await settings.SetAsync(Definition, Tenant, null, "original");
        await work.SaveChanges();
        work.DbContext.SupportTransaction = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => settings.RestoreTenantInheritanceAsync(Definition, _tenant));
        await settings.SetAsync(Definition, Tenant, null, "changed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => work.SaveChanges());
        await AssertInNewScope("original");
    }

    [Fact]
    public async Task First_override_does_not_depend_on_global_revision_but_another_first_writer_must_reload()
    {
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("__tenant", _tenant);
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        await work.GetSettingService()!.SetAsync(Definition, Global, null, "A");
        await work.SaveChanges();
        var revision = await client.ReadWriteRevision(Definition);
        Assert.Empty(revision);
        await work.GetSettingService()!.SetAsync(Definition, Global, null, "B");
        await work.SaveChanges();
        const string edit = """
            mutation($request: EditSettingRequest!) { editSetting(request: $request) { name value } }
            """;
        object Write(string value) => new { request = new { name = Definition.Name, scope = "Tenant", revision, value } };
        var (first, _) = await client.PostGqlRequest(edit, Write("first"));
        Assert.Null(first["errors"]);
        var (stale, _) = await client.PostGqlRequest(edit, Write("second"), ignoreError: true);
        Assert.Equal("Conflict", stale["errors"]![0]!["extensions"]!["code"]!.GetValue<string>());
        await AssertInNewScope("first");
    }

    private async Task AssertInNewScope(string expected)
    {
        using var reader = RootService.CreateScope();
        using var tenant = reader.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(_tenant);
        await AssertEffective(reader.ServiceProvider.GetRequiredService<ISettingService>(), Tenant, expected);
    }

    private async Task WithStaleTenantKey(Func<ISettingService, Task> verify)
    {
        using var reader = RootService.CreateScope();
        using var tenant = reader.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(_tenant);
        var redis = reader.ServiceProvider.GetRequiredService<IRedisDatabase>();
        var key = $"Setting:Tenant:{_tenant}:{Definition}";
        try
        {
            var stale = new { Name = Definition, Scope = Tenant, ScopedKey = _tenant, Value = "stale" };
            Assert.True(await redis.AddAsync(key, stale));
            Assert.Equal("stale", (await redis.GetAsync<JsonObject>(key))!["value"]!.GetValue<string>());
            await verify(reader.ServiceProvider.GetRequiredService<ISettingService>());
        }
        finally
        {
            await redis.RemoveAsync(key);
        }
    }

    private static async Task AssertEffective(ISettingService settings, SettingScopeEnumeration scope, string value)
    {
        var single = await settings.GetSetting(Definition);
        Assert.Equal(value, single.Value!.GetValue<string>());
        Assert.Equal(scope, single.Scope);
        var active = (await settings.GetActiveSettings()).Single(item => item.Name == Definition);
        Assert.Equal(value, active.Value!.GetValue<string>());
        Assert.Equal(scope, active.Scope);
        Assert.Equal(single.ScopedKey, active.ScopedKey);
    }
}

public sealed class ConsistencySettings(string name, JsonNode? defaultValue = null)
    : SettingDefinition(name, [Global, Tenant, User], defaultValue: defaultValue)
{
    public static ConsistencySettings Mode { get; } = new("ConsistencyMode");
    public static ConsistencySettings FirstWrite { get; } = new("ConsistencyFirstWrite");
    public static ConsistencySettings Profile { get; } = new("ConsistencyProfile", new JsonObject { ["theme"] = "light" });
}
