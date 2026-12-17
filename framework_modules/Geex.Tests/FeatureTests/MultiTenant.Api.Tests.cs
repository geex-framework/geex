using Geex.Extensions.Authorization;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.MultiTenant.Api;
using HotChocolate;
using HotChocolate.Execution;
using MongoDB.Driver;
using Geex.Extensions.Requests.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Geex.Abstractions;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using MongoDB.Bson;
using System.Text.Json.Nodes;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class MultiTenantApiTests : TestsBase
    {
        public MultiTenantApiTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DuplicateTenantCodeShouldReturnValidationError(bool concurrent)
        {
            var code = $"duplicate_{ObjectId.GenerateNewId()}";
            var client = SuperAdminClient;
            const string create = """
                mutation($code: String!, $name: String!) {
                    createTenant(request: { code: $code, name: $name }) { name }
                }
                """;
            var first = client.PostGqlRequest(create, new { code, name = "First" }, ignoreError: true);
            if (!concurrent) await first;
            var second = client.PostGqlRequest(create, new { code, name = "Second" }, ignoreError: true);
            var results = await Task.WhenAll(first, second);
            var created = results.Single(x => x.responseData["errors"] == null).responseData["data"]["createTenant"];
            var rejected = results.Single(x => x.responseData["errors"] != null);
            var error = rejected.responseData["errors"][0];
            ((string)error["extensions"]["code"]).ShouldBe("VALIDATION_ERROR");
            ((string)error["message"]).ShouldContain("租户编码已存在");
            rejected.responseString.ShouldNotContain("E11000");

            var (saved, _) = await client.PostGqlRequest("query($code: String!) { tenant(code: $code) { name } }", new { code });
            ((string)saved["data"]["tenant"]["name"]).ShouldBe((string)created["name"]);
        }

        [Fact]
        public async Task QueryTenantsShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var query = """
                query {
                    tenants(skip: 0, take: 10) {
                        items {
                            code
                            name
                            isEnabled
                            externalInfo
                        }
                        pageInfo {
                            hasPreviousPage
                            hasNextPage
                        }
                        totalCount
                    }
                }
                """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query);

            // Assert
            responseData["data"]["tenants"]["totalCount"].GetValue<int>().ShouldBeGreaterThanOrEqualTo(0);
        }

        [Fact]
        public async Task FilterTenantsByCodeShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var targetTenantCode = $"filter_test_{ObjectId.GenerateNewId()}";

            // Prepare data using separate scope
            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.DbContext.Query<Tenant>().Where(x => x.Code == targetTenantCode).DeleteAsync();
                await setupUow.Request(new CreateTenantRequest
                {
                    Code = targetTenantCode,
                    Name = "Filter Test Tenant",
                    ExternalInfo = null
                });
                await setupUow.SaveChanges();
            }

            var query = """
                query($code: String!) {
                    tenants(skip: 0, take: 10, filter: { code: { eq: $code }}) {
                        items {
                            code
                            name
                            isEnabled
                        }
                        totalCount
                    }
                }
                """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, new { code = targetTenantCode });

            // Assert
            var items = responseData["data"]["tenants"]["items"].AsArray();
            items.Count.ShouldBeGreaterThan(0);
            ((string)items[0]["code"]).ShouldBe(targetTenantCode);
        }

        [Fact]
        public async Task CreateTenantMutationShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var testTenantCode = $"create_api_{ObjectId.GenerateNewId()}";

            var query = """
                mutation($code: String!, $name: String!) {
                    createTenant(request: {
                        code: $code
                        name: $name
                        externalInfo: "{\"source\":\"api_test\"}"
                    }) {
                        code
                        name
                        isEnabled
                        externalInfo
                    }
                }
                """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, new { code = testTenantCode, name = "API Created Tenant" });

            // Assert
            var createdTenant = responseData["data"]["createTenant"];
            ((string)createdTenant["code"]).ShouldBe(testTenantCode);
            ((string)createdTenant["name"]).ShouldBe("API Created Tenant");
            ((bool)createdTenant["isEnabled"]).ShouldBe(true);
            createdTenant["externalInfo"].ShouldNotBeNull();
        }

        [Fact]
        public async Task EditTenantMutationShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var testTenantCode = $"edit_api_{ObjectId.GenerateNewId()}";

            // Prepare data using separate scope
            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.DbContext.Query<Tenant>().Where(x => x.Code == testTenantCode).DeleteAsync();
                await setupUow.Request(new CreateTenantRequest
                {
                    Code = testTenantCode,
                    Name = "Original API Tenant",
                    ExternalInfo = null
                });
                await setupUow.SaveChanges();
            }

            var query = """
                mutation($code: String!, $name: String!) {
                    editTenant(request: {
                        code: $code
                        name: $name
                    }) {
                        code
                        name
                        isEnabled
                    }
                }
                """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, new { code = testTenantCode, name = "Updated API Tenant" });

            // Assert
            var editedTenant = responseData["data"]["editTenant"];
            ((string)editedTenant["code"]).ShouldBe(testTenantCode);
            ((string)editedTenant["name"]).ShouldBe("Updated API Tenant");
        }

        private const string SetAvailability = """
            mutation($code: String!, $isEnabled: Boolean!) {
                setTenantAvailability(request: { code: $code, isEnabled: $isEnabled })
            }
            """;

        [Fact]
        public async Task SetTenantAvailabilityMutationShouldPersistTheRequestedStateOnRetry()
        {
            var code = $"availability_{ObjectId.GenerateNewId()}";
            using var client = SuperAdminClient;
            await client.PostGqlRequest("mutation($code: String!) { createTenant(request: { code: $code, name: \"Tenant\" }) { code } }", new { code });
            foreach (var isEnabled in new[] { false, false, true, true })
            {
                var (updated, _) = await client.PostGqlRequest(SetAvailability, new { code, isEnabled });
                ((bool)updated["data"]["setTenantAvailability"]).ShouldBe(isEnabled);
                var (saved, _) = await client.PostGqlRequest("mutation($code: String!) { checkTenant(code: $code) { isEnabled } }", new { code });
                ((bool)saved["data"]["checkTenant"]["isEnabled"]).ShouldBe(isEnabled);
            }
        }

        [Fact]
        public async Task SetTenantAvailabilityRequiresExplicitStateAndTenantEditPermission()
        {
            var code = $"permission_{ObjectId.GenerateNewId()}";
            var username = "tenant_editor_" + ObjectId.GenerateNewId();
            string userId;
            using (var setup = RootService.CreateScope())
            {
                var uow = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var user = await uow.Request(new CreateUserRequest
                {
                    Username = username, Nickname = username, Password = "TenantEditor123!",
                    IsEnable = true, RoleIds = [], OrgCodes = []
                });
                await uow.Request(new CreateTenantRequest { Code = code, Name = "Tenant" });
                await uow.SaveChanges();
                userId = user.Id;
            }

            using var client = UserClient(username);
            var (denied, _) = await client.PostGqlRequest(SetAvailability, new { code, isEnabled = false }, ignoreError: true);
            ((string)denied["errors"][0]["extensions"]["code"]).ShouldBe("AUTH_NOT_AUTHORIZED");
            using (var grant = RootService.CreateScope())
            {
                await grant.ServiceProvider.GetRequiredService<IRbacEnforcer>()
                    .SetPermissionsAsync(userId, [MultiTenantPermission.TenantPermission.Edit.Value]);
                await grant.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChanges();
            }
            var (missing, _) = await client.PostGqlRequest("mutation($code: String!) { setTenantAvailability(request: { code: $code }) }", new { code }, ignoreError: true);
            ((string)missing["errors"][0]["message"]).ShouldContain("isEnabled");
            using var admin = SuperAdminClient;
            var (unchanged, _) = await admin.PostGqlRequest("query($code: String!) { tenant(code: $code) { isEnabled } }", new { code });
            ((bool)unchanged["data"]["tenant"]["isEnabled"]).ShouldBeTrue();
            var (allowed, _) = await client.PostGqlRequest(SetAvailability, new { code, isEnabled = false });
            ((bool)allowed["data"]["setTenantAvailability"]).ShouldBeFalse();
        }

        [Fact]
        public async Task TenantUniqueIndexRaceShouldMapToGraphQLValidationError()
        {
            var code = $"concurrent_{ObjectId.GenerateNewId()}";
            using var winner = RootService.CreateScope();
            using var loser = RootService.CreateScope();
            var first = winner.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var second = loser.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await first.Request(new CreateTenantRequest { Code = code, Name = "First" });
            await second.Request(new CreateTenantRequest { Code = code, Name = "Second" });
            // 让另一工作单元在业务校验后/索引写入前提交.
            second.PreSaveChanges += () => first.SaveChanges();
            var conflict = await Should.ThrowAsync<MongoBulkWriteException<Tenant>>(() => second.SaveChanges());
            var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
            var handler = executor.Services.GetRequiredService<IErrorHandler>();
            var error = handler.Handle(handler.CreateUnexpectedError(conflict).Build());
            error.Code.ShouldBe("VALIDATION_ERROR");
            error.Message.ShouldContain("租户编码已存在");
            error.Message.ShouldNotContain("E11000");
        }

        [Fact]
        public async Task CheckTenantMutationShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var testTenantCode = $"check_api_{ObjectId.GenerateNewId()}";

            // Prepare data using separate scope
            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.DbContext.Query<Tenant>().Where(x => x.Code == testTenantCode).DeleteAsync();
                await setupUow.Request(new CreateTenantRequest
                {
                    Code = testTenantCode,
                    Name = "Check API Tenant",
                    ExternalInfo = null
                });
                await setupUow.SaveChanges();
            }

            var query = """
                mutation($code: String!) {
                    checkTenant(code: $code) {
                        code
                        name
                        isEnabled
                    }
                }
                """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, new { code = testTenantCode });

            // Assert
            var checkedTenant = responseData["data"]["checkTenant"];
            checkedTenant.ShouldNotBeNull();
            ((string)checkedTenant["code"]).ShouldBe(testTenantCode);
            ((string)checkedTenant["name"]).ShouldBe("Check API Tenant");
        }

        [Fact]
        public async Task CheckNonExistentTenantShouldReturnNull()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var nonExistentCode = $"nonexistent_{ObjectId.GenerateNewId()}";

            var query = """
                mutation($code: String!) {
                    checkTenant(code: $code) {
                        code
                        name
                    }
                }
                """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, new { code = nonExistentCode });

            // Assert
            responseData["data"]["checkTenant"].ShouldBeNull();
        }

        [Fact]
        public async Task FilterTenantsByIsEnabledShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var query = """
                query {
                    tenants(skip: 0, take: 10, filter: { isEnabled: { eq: true } }) {
                        items {
                            code
                            name
                            isEnabled
                        }
                        totalCount
                    }
                }
                """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query);

            // Assert
            var items = responseData["data"]["tenants"]["items"].AsArray();
            foreach (var item in items)
            {
                ((bool)item["isEnabled"]).ShouldBe(true);
            }
        }

        [Fact]
        public async Task CreateTenantWithInvalidDataShouldFail()
        {
            // Arrange
            var client = this.SuperAdminClient;

            var query = """
                mutation {
                    createTenant(request: {
                        code: ""
                        name: ""
                    }) {
                        code
                        name
                    }
                }
                """;

            // Act & Assert
            var (responseData, responseString) = await client.PostGqlRequest(query, ignoreError: true);
            responseData["errors"].ShouldNotBeNull();
        }

        [Fact]
        public async Task CheckTenantWithExternalInfoShouldWork()
        {
            var client = SuperAdminClient;
            var testTenantCode = $"check_ext_{ObjectId.GenerateNewId()}";

            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await setupUow.DbContext.Query<Tenant>().Where(x => x.Code == testTenantCode).DeleteAsync();
                await setupUow.Request(new CreateTenantRequest
                {
                    Code = testTenantCode,
                    Name = "External Tenant",
                    ExternalInfo = JsonNode.Parse("{\"source\":\"external\"}")
                });
                await setupUow.SaveChanges();
            }

            var mutation = """
                mutation($code: String!) {
                    checkTenant(code: $code) { code name isEnabled }
                }
                """;
            var (responseData, responseString) = await client.PostGqlRequest(mutation, new { code = testTenantCode });
            responseString.ShouldNotContain("errors");
            ((string)responseData["data"]["checkTenant"]["code"]).ShouldBe(testTenantCode);
        }

        [Fact]
        public async Task QueryTenantByCodeShouldWork()
        {
            var client = SuperAdminClient;
            var testTenantCode = $"query_one_{ObjectId.GenerateNewId()}";

            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await setupUow.Request(new CreateTenantRequest { Code = testTenantCode, Name = "Single Tenant" });
                await setupUow.SaveChanges();
            }

            var query = """
                query($code: String!) {
                    tenant(code: $code) { code name }
                }
                """;
            var (responseData, _) = await client.PostGqlRequest(query, new { code = testTenantCode });
            ((string)responseData["data"]["tenant"]["code"]).ShouldBe(testTenantCode);
        }

        [Fact]
        public async Task DeleteTenantShouldWork()
        {
            var client = SuperAdminClient;
            var testTenantCode = $"delete_{ObjectId.GenerateNewId()}";

            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await setupUow.Request(new CreateTenantRequest { Code = testTenantCode, Name = "Delete Tenant" });
                await setupUow.SaveChanges();
            }

            var mutation = """
                mutation($code: String!) {
                    deleteTenant(request: { code: $code })
                }
                """;
            var (responseData, responseString) = await client.PostGqlRequest(mutation, new { code = testTenantCode });
            responseString.ShouldNotContain("errors");
            ((bool)responseData["data"]["deleteTenant"]).ShouldBeTrue();
        }
    }
}
