using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core.Casbin;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.MultiTenant.Core;
using Geex.Extensions.MultiTenant.Api;
using Geex.MultiTenant;
using Geex.Storage;
using Geex.Validation;
using HotChocolate;
using HotChocolate.Execution;
using MongoDB.Driver;
using Geex.Extensions.Requests.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using MongoDB.Entities;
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
            await TestExtensions.WriteBusinessEvidence(nameof(DuplicateTenantCodeShouldReturnValidationError),
                new { concurrent, results = results.Select(item => new
                {
                    created = item.responseData["data"]?["createTenant"]?["name"],
                    error = item.responseData["errors"]?[0]?["extensions"]?["code"],
                    message = item.responseData["errors"]?[0]?["message"]
                }) });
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
                setupUow.Create(new CreateTenantRequest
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
            responseData["errors"].ShouldBeNull(responseString);
            var createdTenant = responseData["data"]["createTenant"];
            ((string)createdTenant["code"]).ShouldBe(testTenantCode);
            ((string)createdTenant["name"]).ShouldBe("API Created Tenant");
            ((bool)createdTenant["isEnabled"]).ShouldBe(true);
            createdTenant["externalInfo"].ShouldNotBeNull();

            var (read, body) = await client.PostGqlRequest(
                "query($code: String!) { tenant(code: $code) { code name isEnabled externalInfo } }", new { code = testTenantCode });
            read["errors"].ShouldBeNull(body);
            var saved = read["data"]!["tenant"]!;
            saved["code"]!.GetValue<string>().ShouldBe(testTenantCode);
            saved["name"]!.GetValue<string>().ShouldBe("API Created Tenant");
            saved["isEnabled"]!.GetValue<bool>().ShouldBeTrue();
            saved["externalInfo"]!.GetValue<string>().ShouldBe(createdTenant["externalInfo"]!.GetValue<string>());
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
                setupUow.Create(new CreateTenantRequest
                {
                    Code = testTenantCode,
                    Name = "Original API Tenant",
                    ExternalInfo = null
                });
                await setupUow.SaveChanges();
            }

            var query = """
                mutation($code: String!, $name: String!, $revision: String!) {
                    editTenant(request: {
                        revision: $revision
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
            var (read, _) = await client.PostGqlRequest("query($code: String!) { tenantPermissionOptions(code: $code) { tenantRevision } }", new { code = testTenantCode });
            var revision = (string)read["data"]["tenantPermissionOptions"]["tenantRevision"];
            var (responseData, responseString) = await client.PostGqlRequest(query, new { code = testTenantCode, revision, name = "Updated API Tenant" });
            var (stale, _) = await client.PostGqlRequest(query, new { code = testTenantCode, revision, name = "Overwritten" }, ignoreError: true);
            ((string)stale["errors"][0]["extensions"]["code"]).ShouldBe("Conflict");
            var (saved, _) = await client.PostGqlRequest("query($code: String!) { tenant(code: $code) { name } }", new { code = testTenantCode });
            ((string)saved["data"]["tenant"]["name"]).ShouldBe("Updated API Tenant");

            // Assert
            var editedTenant = responseData["data"]["editTenant"];
            ((string)editedTenant["code"]).ShouldBe(testTenantCode);
            ((string)editedTenant["name"]).ShouldBe("Updated API Tenant");
        }

        [Fact]
        public async Task TenantWritesRequireTheReviewedState()
        {
            var code = $"review_{ObjectId.GenerateNewId()}";
            using var client = SuperAdminClient;
            await client.PostGqlRequest("mutation($code: String!) { createTenant(request: { code: $code, name: \"Original\" }) { code } }", new { code });
            var (unreviewed, _) = await client.PostGqlRequest("""
                mutation($code: String!) { setTenantAvailability(request: {code: $code, isEnabled: false}) }
                """, new { code }, ignoreError: true);
            unreviewed["errors"].ShouldNotBeNull();
            var (rename, _) = await client.PostGqlRequest("""
                mutation($code: String!) { editTenant(request: {code: $code, name: "Blind"}) { name } }
                """, new { code }, ignoreError: true);
            rename["errors"].ShouldNotBeNull();
            var (read, _) = await client.PostGqlRequest("query($code: String!) { tenant(code: $code) { name isEnabled } }", new { code });
            ((string)read["data"]["tenant"]["name"]).ShouldBe("Original");
            ((bool)read["data"]["tenant"]["isEnabled"]).ShouldBeTrue();
        }

        private const string SetAvailability = """
            mutation($code: String!, $isEnabled: Boolean!, $version: String!) {
                setTenantAvailability(request: { code: $code, isEnabled: $isEnabled, version: $version })
            }
            """;

        [Theory]
        [InlineData("add-user")]
        [InlineData("disable-user")]
        [InlineData("remove-user")]
        [InlineData("add-org")]
        [InlineData("remove-org")]
        [InlineData("add-role")]
        [InlineData("remove-role")]
        public async Task AvailabilityRequiresTheSameScopeUntilCommit(string operation)
        {
            var code = $"scope_{ObjectId.GenerateNewId()}";
            var other = $"other_{ObjectId.GenerateNewId()}";
            using (var setup = RootService.CreateScope())
            {
                var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
                work.Create(new CreateTenantRequest { Code = code, Name = "Target" });
                work.Create(new CreateTenantRequest { Code = other, Name = "Other" });
                await work.SaveChanges();
            }
            async Task Change(string op)
            {
                using var scope = RootService.CreateScope();
                using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                switch (op)
                {
                    case "add-user":
                        work.Create(new CreateUserRequest { Username = "operator", Nickname = "Operator",
                            Password = "Test-password1!", IsEnable = true, RoleIds = [], Organizations = [] });
                        break;
                    case "disable-user": work.Query<User>().Single(x => x.Username == "operator").IsEnable = false; break;
                    case "remove-user": await work.Query<User>().Single(x => x.Username == "operator").DeleteAsync(); break;
                    case "add-org": await work.Request(new CreateOrgRequest { Code = "sales", Name = "Sales" }); break;
                    case "remove-org": await work.Query<Org>().Single(x => x.Code == "sales").DeleteAsync(); break;
                    case "add-role": work.Create(new CreateRoleRequest { RoleCode = "reviewer", RoleName = "Reviewer" }); break;
                    case "remove-role": await work.Query<Role>().Single(x => x.Code == "reviewer").DeleteAsync(); break;
                    default: throw new ArgumentException(op);
                }
                await work.SaveChanges();
            }
            if (!operation.StartsWith("add-")) await Change("add-" + operation.Split('-')[1]);
            using var pending = RootService.CreateScope();
            var writer = pending.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var stamp = writer.Query<Tenant>().Single(x => x.Code == code).SessionStamp;
            var version = TenantImpact.Read(writer, code).Version;
            await writer.Request(new SetTenantAvailabilityRequest(code, false, version));
            await Change(operation);
            await Should.ThrowAsync<global::MongoDB.Entities.Exceptions.RevisionConflictException>(async () => await writer.SaveChanges());

            using var retry = RootService.CreateScope();
            var fresh = retry.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var current = fresh.Query<Tenant>().Single(x => x.Code == code);
            current.SessionStamp.ShouldBe(stamp);
            current.IsEnabled.ShouldBeTrue();
            var latest = TenantImpact.Read(fresh, code).Version;
            latest.ShouldNotBe(version);
            await fresh.Request(new SetTenantAvailabilityRequest(code, false, latest));
            await fresh.SaveChanges();
            using var verify = RootService.CreateScope();
            var tenants = verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Tenant>();
            tenants.Single(x => x.Code == code).IsEnabled.ShouldBeFalse();
            tenants.Single(x => x.Code == other).IsEnabled.ShouldBeTrue();
        }

        [Fact]
        public async Task SetTenantAvailabilityMutationShouldPersistTheRequestedStateOnRetry()
        {
            var code = $"availability_{ObjectId.GenerateNewId()}";
            using var client = SuperAdminClient;
            await client.PostGqlRequest("mutation($code: String!) { createTenant(request: { code: $code, name: \"Tenant\" }) { code } }", new { code });
            string? ReadStamp()
            {
                using var scope = RootService.CreateScope();
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                return work.DbContext.Query<Tenant>().Single(x => x.Code == code).SessionStamp;
            }

            var enabled = true;
            var stamp = ReadStamp();
            string? original = null;
            foreach (var isEnabled in new[] { false, false, true, true })
            {
                var (preview, _) = await client.PostGqlRequest("query($code: String!) { tenantImpact(code: $code) { version } }", new { code });
                var version = (string)preview["data"]["tenantImpact"]["version"];
                original ??= version;
                var (updated, _) = await client.PostGqlRequest(SetAvailability, new { code, isEnabled, version });
                ((bool)updated["data"]["setTenantAvailability"]).ShouldBe(isEnabled);
                var (saved, _) = await client.PostGqlRequest("mutation($code: String!) { checkTenant(code: $code) { isEnabled } }", new { code });
                ((bool)saved["data"]["checkTenant"]["isEnabled"]).ShouldBe(isEnabled);
                var persistedStamp = ReadStamp();
                if (enabled == isEnabled) persistedStamp.ShouldBe(stamp);
                else persistedStamp.ShouldNotBe(stamp);
                stamp = persistedStamp;
                enabled = isEnabled;
            }
            var (obsolete, _) = await client.PostGqlRequest(SetAvailability, new { code, isEnabled = false, version = original }, ignoreError: true);
            ((string)obsolete["errors"][0]["extensions"]["code"]).ShouldBe("Conflict");
            ReadStamp().ShouldBe(stamp);
            var (current, _) = await client.PostGqlRequest("query($code: String!) { tenantImpact(code: $code) { version isEnabled code name } }", new { code });
            ((string)current["data"]["tenantImpact"]["code"]).ShouldBe(code);
            ((string)current["data"]["tenantImpact"]["name"]).ShouldBe("Tenant");
            ((bool)current["data"]["tenantImpact"]["isEnabled"]).ShouldBeTrue();
            using (var setup = RootService.CreateScope())
            {
                using var tenant = setup.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
                var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
                work.Create(new CreateUserRequest { Username = "extra", Nickname = "Extra", Password = "Local-test1!", IsEnable = true, RoleIds = [], Organizations = [] });
                await work.SaveChanges();
            }
            var (changed, _) = await client.PostGqlRequest(SetAvailability, new { code, isEnabled = false, version = (string)current["data"]["tenantImpact"]["version"] }, ignoreError: true);
            ((string)changed["errors"][0]["extensions"]["code"]).ShouldBe("Conflict");
            var (after, _) = await client.PostGqlRequest("query($code: String!) { tenantImpact(code: $code) { isEnabled enabledUserCount } }", new { code });
            ((bool)after["data"]["tenantImpact"]["isEnabled"]).ShouldBeTrue();
            ((int)after["data"]["tenantImpact"]["enabledUserCount"]).ShouldBe(1);
            ReadStamp().ShouldBe(stamp);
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
                var user = uow.Create(new CreateUserRequest
                {
                    Username = username, Nickname = username, Password = "TenantEditor123!",
                    IsEnable = true, RoleIds = [], Organizations = []
                });
                uow.Create(new CreateTenantRequest { Code = code, Name = "Tenant" });
                await uow.SaveChanges();
                userId = user.Id;
            }

            using var client = UserClient(username);
            var (denied, _) = await client.PostGqlRequest(SetAvailability, new { code, isEnabled = false, version = "denied" }, ignoreError: true);
            ((string)denied["errors"][0]["extensions"]["code"]).ShouldBe("AUTH_NOT_AUTHORIZED");
            await SaveUserPermissions(userId, MultiTenantPermission.TenantPermission.Edit);
            var (missing, _) = await client.PostGqlRequest("mutation($code: String!) { setTenantAvailability(request: { code: $code, version: \"unused\" }) }", new { code }, ignoreError: true);
            ((string)missing["errors"][0]["message"]).ShouldContain("isEnabled");
            using var admin = SuperAdminClient;
            const string readState = "query($code: String!) { tenant(code: $code) { code isEnabled } }";
            var (unchanged, _) = await admin.PostGqlRequest(readState, new { code });
            unchanged["errors"].ShouldBeNull();
            unchanged["data"]!["tenant"]!["code"]!.GetValue<string>().ShouldBe(code);
            ((bool)unchanged["data"]["tenant"]["isEnabled"]).ShouldBeTrue();
            var (preview, _) = await client.PostGqlRequest("query($code: String!) { tenantImpact(code: $code) { version } }", new { code });
            preview["errors"].ShouldBeNull();
            var (allowed, _) = await client.PostGqlRequest(SetAvailability, new { code, isEnabled = false, version = (string)preview["data"]["tenantImpact"]["version"] });
            allowed["errors"].ShouldBeNull();
            ((bool)allowed["data"]["setTenantAvailability"]).ShouldBeFalse();

            var (persisted, _) = await admin.PostGqlRequest(readState, new { code });
            persisted["errors"].ShouldBeNull();
            persisted["data"]!["tenant"]!["code"]!.GetValue<string>().ShouldBe(code);
            persisted["data"]!["tenant"]!["isEnabled"]!.GetValue<bool>().ShouldBeFalse();
        }

        private sealed class CommitPeerAfterPreflight : Entity<CommitPeerAfterPreflight>
        {
            internal IUnitOfWork Peer { get; init; }

            public override async Task<ValidationResult> Validate(CancellationToken cancellation = default)
            {
                await Peer.SaveChanges(cancellation);
                return ValidationResult.Success;
            }
        }

        [Fact]
        public async Task TenantUniqueIndexRaceShouldMapToGraphQLValidationError()
        {
            var code = $"concurrent_{ObjectId.GenerateNewId()}";
            using var winner = RootService.CreateScope();
            using var loser = RootService.CreateScope();
            var first = winner.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var second = loser.ServiceProvider.GetRequiredService<IUnitOfWork>();
            first.Create(new CreateTenantRequest { Code = code, Name = "First" });
            await using var transaction = second.StartExplicitTransaction();
            second.Create(new CreateTenantRequest { Code = code, Name = "Second" });
            // 所有保存前检查已通过, 但索引尚未写入时由另一工作单元提交.
            second.Attach(new CommitPeerAfterPreflight { Peer = first });
            var tenants = second.DbContext.Collection<Tenant>();
            (await tenants.Find(second.DbContext.Session, x => x.Code == code).AnyAsync()).ShouldBeFalse();
            var conflict = await Should.ThrowAsync<MongoException>(() => second.SaveChanges());
            var http = RootService.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
            var previous = http.HttpContext;
            http.HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = loser.ServiceProvider };
            try
            {
                var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
                var handler = executor.Services.GetRequiredService<IErrorHandler>();
                var error = handler.Handle(handler.CreateUnexpectedError(conflict).Build());
                error.Code.ShouldBe("VALIDATION_ERROR");
                error.Message.ShouldContain("租户编码已存在");
                error.Message.ShouldNotContain("E11000");
                (await tenants.Find(x => x.Code == code).SingleAsync()).Name.ShouldBe("First");
            }
            finally { http.HttpContext = previous; }
        }

        [Fact]
        public async Task AnonymousClientCanCheckTenantBeforeLogin()
        {
            // Arrange
            using var client = AnonymousClient;
            var testTenantCode = $"check_api_{ObjectId.GenerateNewId()}";

            // Prepare data using separate scope
            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.DbContext.Query<Tenant>().Where(x => x.Code == testTenantCode).DeleteAsync();
                setupUow.Create(new CreateTenantRequest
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
            using var client = AnonymousClient;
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
                setupUow.Create(new CreateTenantRequest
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
                setupUow.Create(new CreateTenantRequest { Code = testTenantCode, Name = "Single Tenant" });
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

        private const string Initialize = """
            mutation($code: String!, $username: String!, $permissions: [AppPermission!]!) {
              createTenant(request: {
                code: $code, name: "Demo", allowedPermissions: $permissions, initialization: {
                  adminUsername: $username, password: "test-tenant-password"
                }
              }) { code isEnabled }
            }
            """;

        [Fact]
        public async Task RepeatedProvisioningReportsDuplicateTenantAndKeepsOriginalAdministrator()
        {
            var code = "repeat_" + ObjectId.GenerateNewId();
            var request = new { code, username = "admin", permissions = new[] { "identity_query_users" } };
            using var client = SuperAdminClient;
            var (created, _) = await client.PostGqlRequest(Initialize, request);
            created["errors"].ShouldBeNull();
            var (repeated, _) = await client.PostGqlRequest(Initialize,
                request with { permissions = new[] { "identity_query_roles" } }, ignoreError: true);
            var error = repeated["errors"]!.AsArray().Single()!;
            using var read = RootService.CreateScope();
            var work = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var current = read.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var user = work.Query<IUser>().Single(x => x.TenantCode == code);
            var role = work.Query<IRole>().Single(x => x.TenantCode == code && x.Code == Role.AdminCode);
            var org = work.Query<IOrg>().Single(x => x.TenantCode == code);
            var tenant = work.Query<Tenant>().Single(x => x.Code == code);
            await TestExtensions.WriteBusinessEvidence(nameof(RepeatedProvisioningReportsDuplicateTenantAndKeepsOriginalAdministrator),
                new { code, errorCode = error["extensions"]?["code"], errorMessage = error["message"], user.Id, user.Permissions });
            tenant.IsEnabled.ShouldBeTrue();
            user.RoleIds.ShouldBe([role.Id]);
            user.OrgCodes.ShouldBe([org.Code]);
            user.Permissions.ShouldBe(request.permissions);
            error["extensions"]!["code"]!.GetValue<string>().ShouldBe("VALIDATION_ERROR");
            error["message"]!.GetValue<string>().ShouldContain("租户编码已存在");
        }

        [Theory]
        [InlineData(GeexConstants.SuperAdminId)]
        [InlineData(GeexConstants.SuperAdminName)]
        public async Task TenantInitializationRejectsReservedLoginIdentifiers(string username)
        {
            var code = "reserved_" + ObjectId.GenerateNewId();
            using var client = SuperAdminClient;
            var (result, _) = await client.PostGqlRequest(Initialize,
                new { code, username, permissions = new[] { "identity_query_users" } }, ignoreError: true);

            var error = result["errors"]?.AsArray().Single();
            await TestExtensions.WriteBusinessEvidence(nameof(TenantInitializationRejectsReservedLoginIdentifiers),
                new { username, code, error });
            error.ShouldNotBeNull();
            error["message"]!.GetValue<string>().ShouldContain("保留");
            AssertTenantAbsent(code);
        }

        [Fact]
        public async Task TenantInitializationCreatesSelectedAccessAndRetainsRecordsAcrossDisable()
        {
            var code = "init_" + ObjectId.GenerateNewId();
            const string username = "admin";
            var client = SuperAdminClient;
            var (result, _) = await client.PostGqlRequest(Initialize,
                new { code, username, permissions = new[] { "identity_query_users" } });
            ((string)result["data"]["createTenant"]["code"]).ShouldBe(code);

            using var scope = RootService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var user = uow.Query<IUser>().Single(x => x.TenantCode == code);
            user.Username.ShouldBe(username);
            var role = uow.Query<IRole>().Single(x => x.TenantCode == code && x.Code == Role.AdminCode);
            role.IsDefault.ShouldBeFalse();
            role.IsStatic.ShouldBeTrue();
            user.RoleIds.Single().ShouldBe(role.Id);
            user.OrgCodes.Single().ShouldBe(uow.Query<IOrg>().Single(x => x.TenantCode == code).Code);
            var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
            enforcer.GetPermissions(user.Id).ShouldBe(new[] { "identity_query_users" });
            for (var step = 0; step < 3; step++)
            {
                var enabled = step != 1;
                var (preview, _) = await client.PostGqlRequest("""
                    query($code: String!) { tenantImpact(code: $code) {
                        version isEnabled userCount enabledUserCount orgCount roleCount
                    } }
                    """, new { code });
                var impact = preview["data"]["tenantImpact"];
                ((bool)impact["isEnabled"]).ShouldBe(enabled);
                ((int)impact["roleCount"]).ShouldBe(2);
                foreach (var field in new[] { "userCount", "enabledUserCount", "orgCount" })
                    ((int)impact[field]).ShouldBe(1);
                if (step == 2) break;
                await client.PostGqlRequest(SetAvailability, new { code, isEnabled = !enabled, version = (string)impact["version"] });
            }
        }

        [Theory]
        [InlineData("   ", "Demo")]
        [InlineData("tenantBlankName", "  ")]
        public async Task TenantRejectsBlankIdentity(string code, string name)
        {
            var (response, _) = await SuperAdminClient.PostGqlRequest("""
                mutation($code: String!, $name: String!) {
                    createTenant(request: { code: $code, name: $name }) { code }
                }
                """, new { code, name }, ignoreError: true);
            response["errors"].ShouldNotBeNull();
            AssertTenantAbsent(code);
        }

        [Fact]
        public async Task TenantInitializationRollsBackWithLaterMutationFailure()
        {
            var code = "rollback_" + ObjectId.GenerateNewId();
            using var scope = RootService.CreateScope();
            var rules = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<CasbinRule>();
            var originalCount = await rules.CountDocumentsAsync(Builders<CasbinRule>.Filter.Empty);
            var mutation = Initialize.Insert(Initialize.LastIndexOf('}'),
                "stop: setTenantAvailability(request: { code: \"missing_" + code + "\", isEnabled: false, version: \"missing\" }) ");
            var (result, _) = await SuperAdminClient.PostGqlRequest(mutation,
                new { code, username = "admin", permissions = new[] { "identity_query_roles" } }, ignoreError: true);
            result["errors"][0]["path"][0].ToString().ShouldBe("stop");
            (await rules.CountDocumentsAsync(Builders<CasbinRule>.Filter.Empty)).ShouldBe(originalCount);
            AssertTenantAbsent(code);
        }

        [Fact]
        public async Task HostCreatorCanOpenBusinessPermissionsButCannotDelegateTenantManagement()
        {
            var code = "auth_" + ObjectId.GenerateNewId();
            var username = "restricted_" + ObjectId.GenerateNewId();
            string id;
            using (var scope = RootService.CreateScope())
            {
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                id = (work.Create(new CreateUserRequest { Username = username, Password = "tenant-test" })).Id;
                await work.SaveChanges();
            }
            using var client = UserClient(username);
            var request = new { code, username = "admin", permissions = new[] { "identity_query_users" } };
            var (denied, _) = await client.PostGqlRequest(Initialize, request, ignoreError: true);
            denied["errors"][0]["extensions"]["code"].ToString().ShouldBe("AUTH_NOT_AUTHORIZED");
            await SaveUserPermissions(id, MultiTenantPermission.TenantPermission.Create);
            var (unavailable, _) = await client.PostGqlRequest(Initialize,
                request with { permissions = new[] { MultiTenantPermission.TenantPermission.Edit.Value } }, ignoreError: true);
            unavailable["errors"][0]["message"].ToString().ShouldContain("只能选择");
            var (empty, _) = await client.PostGqlRequest(Initialize,
                new { code, username = "admin", permissions = Array.Empty<string>() }, ignoreError: true);
            empty["errors"][0]["extensions"]["code"].ToString().ShouldBe("VALIDATION_ERROR");
            AssertTenantAbsent(code);
            var (initialized, _) = await client.PostGqlRequest(Initialize, request with { code = code + "_initialized" });
            initialized["errors"].ShouldBeNull();
            var (created, _) = await client.PostGqlRequest(
                "mutation($code: String!) { createTenant(request: { code: $code, name: \"Empty\" }) { code } }", new { code });
            created["data"]["createTenant"]["code"].ToString().ShouldBe(code);
            using var read = RootService.CreateScope();
            var uow = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var tenant = read.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using var current = tenant.Change(code);
            uow.Query<IUser>().Any(x => x.TenantCode == code).ShouldBeFalse();
            var roles = uow.Query<IRole>().Where(x => x.TenantCode == code).ToList();
            roles.Count.ShouldBe(2);
            roles.All(x => x.IsStatic && x.IsEnabled).ShouldBeTrue();
            roles.Single(x => x.IsDefault).Code.ShouldBe(Role.UserCode);
            roles.Single(x => x.Code == Role.UserCode).Permissions.ShouldBeEmpty();
            var expected = AppPermission.DynamicValues.Where(x => x.Mod != "multiTenant").Select(x => x.Value).Order().ToArray();
            roles.Single(x => x.Code == Role.AdminCode).Permissions.Order().ShouldBe(expected);
            uow.Query<Tenant>().Single(x => x.Code == code).PermissionLimit.ShouldBe(expected);
            using (tenant.Change(code + "_initialized"))
                uow.Query<IRole>().Single(x => x.TenantCode == code + "_initialized" && x.Code == Role.AdminCode)
                    .Permissions.ShouldBe(request.permissions);
            uow.Query<IOrg>().Any(x => x.TenantCode == code).ShouldBeFalse();
        }

        private void AssertTenantAbsent(string code)
        {
            using var scope = RootService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.Query<Tenant>().Any(x => x.Code == code).ShouldBeFalse();
            using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            uow.Query<IUser>().Any(x => x.TenantCode == code).ShouldBeFalse();
            uow.Query<IRole>().Any(x => x.TenantCode == code).ShouldBeFalse();
            uow.Query<IOrg>().Any(x => x.TenantCode == code).ShouldBeFalse();
        }

        [Fact]
        public async Task TenantLifecycleUsesAvailabilityInsteadOfDeletion()
        {
            var (result, _) = await SuperAdminClient.PostGqlRequest("""
                query { __schema { mutationType { fields { name } } }
                  permissions: __type(name: "AppPermission") { enumValues { name } } }
                """, new { });
            result["data"]["__schema"]["mutationType"]["fields"].ToString().ShouldContain("setTenantAvailability");
            result["data"]["__schema"]["mutationType"]["fields"].ToString().ShouldNotContain("deleteTenant");
            result["data"]["permissions"].ToString().ShouldNotContain("multiTenant_mutation_deleteTenant");
        }
    }
}
