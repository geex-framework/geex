using Geex.Extensions.Settings;
using Geex.Extensions.Settings.Requests;

using Microsoft.Extensions.DependencyInjection;

using MongoDB.Bson;
using Shouldly;
using System.Text.Json.Nodes;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class SettingsApiTests : TestsBase
    {
        public SettingsApiTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task QuerySettingsShouldWork()
        {
            // Arrange & Act & Assert - GraphQL queries don't need separate scopes
            var client = this.SuperAdminClient;
            var query = """
                query {
                    settings(request: { scope: Global }) {
                        items { id name scope scopedKey value __typename }
                        totalCount __typename
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest( query);

            int totalCount = responseData["data"]["settings"]["totalCount"].GetValue<int>();
            totalCount.ShouldBeGreaterThanOrEqualTo(0);
        }

        [Fact]
        public async Task QueryActiveSettingsShouldWork()
        {
            // Arrange & Act & Assert - GraphQL queries don't need separate scopes
            var client = this.SuperAdminClient;
            var query = """
                query {
                    activeSettings {
                        id name scope scopedKey value __typename
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest( query);

            var activeSettings = responseData["data"]["activeSettings"].AsArray();
            int settingsCount = activeSettings.Count;
            settingsCount.ShouldBeGreaterThan(0);
        }

        [Fact]
        public async Task EditSettingDistinguishesMissingValueAndExplicitNull()
        {
            var definition = TestModuleSettings.GlobalSetting;
            var value = ObjectId.GenerateNewId().ToString();
            using var client = SuperAdminClient;
            const string edit = "mutation($request: EditSettingRequest!) { editSetting(request: $request) { id value } }";
            var (created, _) = await client.PostGqlRequest(edit, new { request = new { name = definition.Name, revision = await client.ReadWriteRevision(definition), scope = "Global", value } });
            var id = created["data"]!["editSetting"]!["id"]!.GetValue<string>();
            var (omitted, _) = await client.PostGqlRequest(edit,
                new { request = new { name = definition.Name, revision = await client.ReadWriteRevision(definition), scope = "Global" } }, ignoreError: true);
            omitted["errors"].ShouldNotBeNull();
            using (var check = RootService.CreateScope())
                check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ISetting>()
                    .Single(x => x.Id == id).Value!.GetValue<string>().ShouldBe(value);
            var (cleared, _) = await client.PostGqlRequest("""
                mutation($name: SettingDefinition!, $revision: String!) {
                    editSetting(request: { name: $name, scope: Global, revision: $revision, value: null }) { id value }
                }
                """, new { name = definition.Name, revision = await client.ReadWriteRevision(definition) });
            cleared["data"]!["editSetting"]!["value"].ShouldBeNull();
            using var read = RootService.CreateScope();
            read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ISetting>().Single(x => x.Id == id).Value.ShouldBeNull();
        }

        [Fact]
        public async Task PersonalSettingMutationCanOnlyWriteTheCurrentUser()
        {
            var owner = GeexConstants.SuperAdminId;
            var other = ObjectId.GenerateNewId().ToString();
            using var client = SuperAdminClient;
            const string write = """
                mutation($name: SettingDefinition!, $id: String!) {
                    editSetting(request: { name: $name, scope: User, scopedKey: $id, revision: "", value: "本人" }) { scopedKey }
                }
                """;
            var name = TestModuleSettings.UserSetting.Name;
            var (saved, _) = await client.PostGqlRequest(write, new { name, id = owner });
            saved["data"]!["editSetting"]!["scopedKey"]!.GetValue<string>().ShouldBe(owner);
            var (denied, _) = await client.PostGqlRequest(write, new { name, id = other }, ignoreError: true);
            denied["errors"].ShouldNotBeNull();
            using var read = RootService.CreateScope();
            read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<ISetting>().Any(x => x.ScopedKey == other).ShouldBeFalse();
        }

        [Fact]
        public async Task EditSettingMutationShouldWork()
        {
            // Arrange
            var testSettingName = TestModuleSettings.GlobalSetting;
            var testValue = ObjectId.GenerateNewId().ToString();

            // Act & Assert - GraphQL mutations are handled by the framework's scope management
            var client = this.SuperAdminClient;
            var query = """
                mutation($name: SettingDefinition!, $value: Any!, $revision: String!) {
                    editSetting(request: { scope: Global, scopedKey: null, name: $name, revision: $revision, value: $value }) {
                        id name scope scopedKey value __typename
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest( query, new { name = testSettingName.Name, revision = await client.ReadWriteRevision(testSettingName), value = testValue });

            ((string)responseData["data"]["editSetting"]["name"]).ShouldBe(testSettingName.Name);
            ((string)responseData["data"]["editSetting"]["value"]).ShouldBe(testValue);
        }

        [Fact]
        public async Task FilterSettingsByNameShouldWork()
        {
            // Arrange - Prepare data using separate scope
            var targetSettingName = TestModuleSettings.GlobalSetting;
            var testValue = ObjectId.GenerateNewId().ToString();

            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.Request(new EditSettingRequest
                {
                    Scope = SettingScopeEnumeration.Global,
                    ScopedKey = null,
                    Name = targetSettingName,
                    Revision = await setupUow.ReadOverrideRevision(targetSettingName, SettingScopeEnumeration.Global, null),
                    Value = JsonValue.Create(testValue)
                });
                await setupUow.SaveChanges();
            }

            // Act & Assert - Query using GraphQL
            var client = this.SuperAdminClient;
            var query = """
                query($name: SettingDefinition!) {
                    settings(request: { scope: Global }, filter: { name: { eq: $name } }) {
                        items { id name scope scopedKey value __typename }
                        totalCount __typename
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest( query, new { name = targetSettingName.Name });

            var items = responseData["data"]["settings"]["items"].AsArray();
            items.Count.ShouldBeGreaterThan(0);

            foreach (var item in items)
            {
                ((string)item["name"]).ShouldBe(targetSettingName.Name);
            }
        }

        [Fact]
        public async Task EditAndVerifySettingShouldWork()
        {
            // Arrange
            var testSettingName = TestModuleSettings.GlobalSetting;
            string testValue = ObjectId.GenerateNewId().ToString();

            // Act - Edit setting using GraphQL
            var client = this.SuperAdminClient;
            var editQuery = """
                mutation($name: SettingDefinition!, $value: Any!, $revision: String!) {
                    editSetting(request: { scope: Global, scopedKey: null, name: $name, revision: $revision, value: $value }) {
                        id name scope scopedKey value __typename
                    }
                }
                """;

            var (editResponseData, _) = await client.PostGqlRequest( editQuery, new { name = testSettingName.Name, revision = await client.ReadWriteRevision(testSettingName), value = testValue });

            // Assert - Edit successful
            ((string)editResponseData["data"]["editSetting"]["name"]).ShouldBe(testSettingName.Name);
            ((string)editResponseData["data"]["editSetting"]["value"]).ShouldBe(testValue);

            // Act - Query to verify using GraphQL
            var queryQuery = """
                query testQuery($name: SettingDefinition!) {
                    settings(request: { scope: Global }, filter: { name: { eq: $name } }) {
                        items { id name scope scopedKey value __typename }
                        totalCount __typename
                    }
                }
                """;

            var (queryResponseData, responseString) = await client.PostGqlRequest( queryQuery, new { name = testSettingName.Name });

            // Assert - Query successful and value updated
            var items = queryResponseData["data"]["settings"]["items"].AsArray();
            items.Count.ShouldBe(1);

            var item = items[0];
            ((string)item["name"]).ShouldBe(testSettingName.Name);
            ((string)item["value"]).ShouldBe(testValue);
        }

        [Fact]
        public async Task ComplexSettingValueMutationShouldWork()
        {
            // Arrange
            var testSettingName = TestModuleSettings.GlobalSetting;
            object[] complexValue = [new { text = "<span class=\"nav-group-text\">系统及配置</span>", icon = default(object), shortcutRoot = false, link = default(object), badge = 0, acl = (string[])["identity_query_orgs"], shortcut = false, i18n = default(object), group = true, hideInBreadcrumb = true }];
            // Act & Assert - GraphQL mutation
            var client = this.SuperAdminClient;
            var query = """
                mutation($name: SettingDefinition!, $value: Any!, $revision: String!) {
                    editSetting(request: { scope: Global, scopedKey: null, name: $name, revision: $revision, value: $value }) {
                        name value __typename
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest( query, new { name = testSettingName.Name, revision = await client.ReadWriteRevision(testSettingName), value = complexValue });

            ((string)responseData["data"]["editSetting"]["name"]).ShouldBe(testSettingName);
        }

        [Fact]
        public async Task FilterSettingsByScopeShouldWork()
        {
            // Arrange - Prepare data using separate scope
            var testSettingName = TestModuleSettings.GlobalSetting;
            var testValue = ObjectId.GenerateNewId().ToString();

            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.Request(new EditSettingRequest
                {
                    Scope = SettingScopeEnumeration.Global,
                    ScopedKey = null,
                    Name = testSettingName,
                    Revision = await setupUow.ReadOverrideRevision(testSettingName, SettingScopeEnumeration.Global, null),
                    Value = JsonValue.Create(testValue)
                });
                await setupUow.SaveChanges();
            }

            // Act & Assert - Query using GraphQL
            var client = this.SuperAdminClient;
            var query = """
                query {
                    settings(request: { scope: Global }, filter: { scope: { eq: Global } }) {
                        items { id name scope scopedKey value }
                        totalCount
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest( query);

            var items = responseData["data"]["settings"]["items"].AsArray();
            items.Count.ShouldBeGreaterThan(0);

            foreach (var item in items)
            {
                ((string)item["scope"]).ShouldBe("Global");
            }
        }

        [Fact]
        public async Task QuerySettingsByTenantScopeShouldWork()
        {
            var tenantCode = $"tenant_setting_{ObjectId.GenerateNewId()}";
            var testValue = ObjectId.GenerateNewId().ToString();

            using (var scope = ScopedService.CreateScope())
            {
                using var tenant = scope.ServiceProvider.GetRequiredService<Geex.MultiTenant.ICurrentTenant>().Change(tenantCode);
                var setupUow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await setupUow.Request(new EditSettingRequest
                {
                    Scope = SettingScopeEnumeration.Tenant,
                    ScopedKey = tenantCode,
                    Name = TestModuleSettings.TenantSetting,
                    Revision = await setupUow.ReadOverrideRevision(TestModuleSettings.TenantSetting, SettingScopeEnumeration.Tenant, tenantCode),
                    Value = JsonValue.Create(testValue)
                });
                await setupUow.SaveChanges();
            }

            var client = SuperAdminClient;
            client.DefaultRequestHeaders.Remove("__tenant");
            client.DefaultRequestHeaders.Add("__tenant", tenantCode);

            var query = """
                query {
                    settings(request: { scope: Tenant, settingDefinitions: [TenantSetting] }) {
                        items { name scope scopedKey value }
                        totalCount
                    }
                }
                """;
            var (responseData, responseString) = await client.PostGqlRequest(query);
            responseString.ShouldNotContain("errors");
            var items = responseData["data"]["settings"]["items"].AsArray();
            items.Count.ShouldBeGreaterThan(0);
            var row = Assert.Single(items, item => (string)item!["name"]! == TestModuleSettings.TenantSetting.Name)!;
            row["value"]!.GetValue<string>().ShouldBe(testValue);
            row["scopedKey"]!.GetValue<string>().ShouldBe(tenantCode);
        }
    }
}
