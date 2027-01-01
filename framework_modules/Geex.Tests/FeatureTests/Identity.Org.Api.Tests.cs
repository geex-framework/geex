using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class IdentityOrgApiTests : TestsBase
    {
        public IdentityOrgApiTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task QueryOrgsShouldWork()
        {
            // Arrange & Act & Assert - GraphQL queries don't need separate scopes
            var client = this.SuperAdminClient;
            var query = """
                query {
                    orgs(skip: 0, take: 10) {
                        items {
                            id
                            code
                            name
                            orgType
                            parentOrgCode
                            allParentOrgCodes
                            allSubOrgCodes
                            directSubOrgCodes
                        }
                        pageInfo {
                            hasPreviousPage
                            hasNextPage
                        }
                        totalCount
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest(query);

            responseData["data"]["orgs"]["totalCount"].GetValue<int>().ShouldBeGreaterThanOrEqualTo(0);
        }

        [Fact]
        public async Task FilterOrgsByCodeShouldWork()
        {
            // Arrange - Prepare data using separate scope
            var targetOrgCode = $"testorg_{ObjectId.GenerateNewId()}";

            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.Request(new CreateOrgRequest
                {
                    Code = targetOrgCode,
                    Name = $"Test Org {ObjectId.GenerateNewId()}",
                    OrgType = OrgTypeEnum.Default
                });
                await setupUow.SaveChanges();
            }

            // Act & Assert - Query using GraphQL
            var client = this.SuperAdminClient;
            var query = """
                query($code: String!) {
                    orgs(skip: 0, take: 10, filter: { code: { eq: $code }}) {
                        items {
                            id
                            code
                            name
                        }
                        totalCount
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest(query, new { code = targetOrgCode });

            var items = responseData["data"]["orgs"]["items"].AsArray();
            items.Count.ShouldBeGreaterThan(0);
            ((string)items[0]["code"]).ShouldBe(targetOrgCode);
        }

        [Fact]
        public async Task FilterOrgsByNameShouldWork()
        {
            // Arrange - Prepare data using separate scope
            var targetOrgName = $"Unique Org Name {ObjectId.GenerateNewId()}";
            var orgCode = $"uniqueorg_{ObjectId.GenerateNewId()}";

            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.Request(new CreateOrgRequest
                {
                    Code = orgCode,
                    Name = targetOrgName,
                    OrgType = OrgTypeEnum.Default
                });
                await setupUow.SaveChanges();
            }

            // Act & Assert - Query using GraphQL
            var client = this.SuperAdminClient;
            var query = """
                query($name: String!) {
                    orgs(skip: 0, take: 10, filter: { name: { eq: $name }}) {
                        items {
                            id
                            code
                            name
                        }
                        totalCount
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest(query, new { name = targetOrgName });

            var items = responseData["data"]["orgs"]["items"].AsArray();
            items.Count.ShouldBeGreaterThan(0);
            ((string)items[0]["name"]).ShouldBe(targetOrgName);
        }

        [Fact]
        public async Task CreateOrgMutationShouldWork()
        {
            // Arrange
            var testOrgCode = $"neworg_{ObjectId.GenerateNewId()}";
            var testOrgName = $"New Organization {ObjectId.GenerateNewId()}";

            // Act & Assert - GraphQL mutation
            var client = this.SuperAdminClient;
            var query = """
                mutation($code: String!, $name: String!) {
                    createOrg(request: {
                        code: $code
                        name: $name
                        orgType: Default
                    }) {
                        id
                        code
                        name
                        orgType
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest(query, new { code = testOrgCode, name = testOrgName });

            responseData["errors"].ShouldBeNull(responseString);
            var createdOrg = responseData["data"]["createOrg"];
            ((string)createdOrg["code"]).ShouldBe(testOrgCode);
            ((string)createdOrg["name"]).ShouldBe(testOrgName);

            var id = createdOrg["id"]!.GetValue<string>();
            var (read, body) = await client.PostGqlRequest(
                "query($id: String!) { orgs(filter: { id: { eq: $id } }) { items { id code name orgType } } }", new { id });
            read["errors"].ShouldBeNull(body);
            var saved = Assert.Single(read["data"]!["orgs"]!["items"]!.AsArray())!;
            saved["id"]!.GetValue<string>().ShouldBe(id);
            saved["code"]!.GetValue<string>().ShouldBe(testOrgCode);
            saved["name"]!.GetValue<string>().ShouldBe(testOrgName);
            saved["orgType"]!.GetValue<string>().ShouldBe("Default");
        }

        [Fact]
        public async Task CreateSubOrgAndFilterByParentCode()
        {
            // Arrange - Prepare parent org data using separate scope
            var parentOrgCode = $"parentorg_{ObjectId.GenerateNewId()}";

            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.Request(new CreateOrgRequest
                {
                    Code = parentOrgCode,
                    Name = $"Parent Org {ObjectId.GenerateNewId()}",
                    OrgType = OrgTypeEnum.Default
                });
                await setupUow.SaveChanges();
            }

            // Act & Assert - Create sub org using GraphQL
            var subOrgCode = $"{parentOrgCode}.suborg_{ObjectId.GenerateNewId()}";
            var subOrgName = $"Sub Organization {ObjectId.GenerateNewId()}";

            var client = this.SuperAdminClient;
            var query = """
                mutation($code: String!, $name: String!) {
                    createOrg(request: {
                        code: $code
                        name: $name
                        orgType: Default
                    }) {
                        id
                        code
                        name
                        parentOrgCode
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest(query, new { code = subOrgCode, name = subOrgName });

            var createdOrg = responseData["data"]["createOrg"];
            ((string)createdOrg["code"]).ShouldBe(subOrgCode);
            ((string)createdOrg["parentOrgCode"]).ShouldBe(parentOrgCode);

            var (children, text) = await client.PostGqlRequest("""
                query($parent: String!) {
                  orgs(filter: { code: { startsWith: $parent }, parentOrgCode: { eq: $parent } }) {
                    items { code }
                    totalCount
                  }
                }
                """, new { parent = parentOrgCode });
            children["errors"].ShouldBeNull(text);
            var page = children["data"]!["orgs"]!;
            page["totalCount"]!.GetValue<int>().ShouldBe(1);
            page["items"]!.AsArray().Single()!["code"]!.GetValue<string>().ShouldBe(subOrgCode);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DeleteOrgMutationShouldWork(bool useLegacyIds)
        {
            // Arrange - Prepare data using separate scope
            var testOrgCode = $"deleteapi_{ObjectId.GenerateNewId()}";
            string orgId;

            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                var org = await setupUow.Request(new CreateOrgRequest
                {
                    Code = testOrgCode,
                    Name = $"Delete API Test Org {ObjectId.GenerateNewId()}",
                    OrgType = OrgTypeEnum.Default
                });
                await setupUow.SaveChanges();
                orgId = org.Id;
            }

            // Act & Assert - Delete using GraphQL
            var client = this.SuperAdminClient;
            var query = useLegacyIds ? """
                mutation($id: String!) {
                    deleteOrg(ids: [$id])
                }
                """ : """
                mutation($id: String!, $revision: String!) {
                    deleteOrg(targets: [{id:$id,revision:$revision}], expectedIds: [$id])
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest(query, new { id = orgId, revision = await client.ReadIdentityRevision("orgs", orgId) });

            bool deleteResult = (bool)responseData["data"]["deleteOrg"];
            deleteResult.ShouldBeTrue();
        }

        [Fact]
        public async Task FixUserOrgMutationShouldWork()
        {
            using var seed = RootService.CreateScope();
            var work = seed.ServiceProvider.GetRequiredService<IUnitOfWork>();
            // pims 宿主放行全部：种子检查与 FixUserOrg 的 InTenant(null) 同口径，只看宿主（空租户）根组织，
            // 避免其他测试在租户内创建的 root 组织被误判为宿主已存在而跳过种子。
            if (!work.Query<Org>().Any(x => x.Code == Org.DefaultRootCode && string.IsNullOrEmpty(x.TenantCode)))
                work.Attach(new Org(Org.DefaultRootCode, "Host headquarters"));
            var user = work.Create(new CreateUserRequest { Username = "repair_" + ObjectId.GenerateNewId(), Password = "Test-1234!" });
            await work.SaveChanges();
            using var client = SuperAdminClient;
            var query = """
                mutation {
                    fixUserOrg
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest(query);

            bool fixResult = (bool)responseData["data"]["fixUserOrg"];
            fixResult.ShouldBeTrue();
            using var read = RootService.CreateScope();
            read.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<IUser>()
                .Single(x => x.Id == user.Id).OrgCodes.ShouldBe([Org.DefaultRootCode]);
        }

        [Fact]
        public async Task QueryOrgHierarchyShouldWork()
        {
            // Arrange - Prepare hierarchy data using separate scope
            var parentCode = $"parent_{ObjectId.GenerateNewId()}";
            var subCode = $"{parentCode}.sub_{ObjectId.GenerateNewId()}";

            using (var scope = ScopedService.CreateScope())
            {
                var setupUow = scope.ServiceProvider.GetService<IUnitOfWork>();
                await setupUow.Request(new CreateOrgRequest
                {
                    Code = parentCode,
                    Name = $"Parent Org {ObjectId.GenerateNewId()}",
                    OrgType = OrgTypeEnum.Default
                });
                await setupUow.Request(new CreateOrgRequest
                {
                    Code = subCode,
                    Name = $"Sub Org {ObjectId.GenerateNewId()}",
                    OrgType = OrgTypeEnum.Default
                });
                await setupUow.SaveChanges();
            }

            // Act & Assert - Query hierarchy using GraphQL
            var client = this.SuperAdminClient;
            var query = """
                query {
                    orgs(skip: 0, take: 100) {
                        items {
                            id
                            code
                            name
                            parentOrgCode
                            allParentOrgCodes
                            directSubOrgCodes
                            allSubOrgCodes
                        }
                    }
                }
                """;

            var (responseData, responseString) = await client.PostGqlRequest(query);

            var items = responseData["data"]["orgs"]["items"].AsArray();

            var parentOrgResult = items.FirstOrDefault(o => ((string)o["code"]) == parentCode);
            var subOrgResult = items.FirstOrDefault(o => ((string)o["code"]) == subCode);

            parentOrgResult.ShouldNotBeNull();
            subOrgResult.ShouldNotBeNull();

            var directSubCodes = parentOrgResult["directSubOrgCodes"].AsArray();
            directSubCodes.Any(x => ((string)x) == subCode).ShouldBeTrue();

            ((string)subOrgResult["parentOrgCode"]).ShouldBe(parentCode);
        }

        [Fact]
        public async Task QueryOrgsCache_AsAnonymous_ReturnsEmptyWithoutError()
        {
            using var client = AnonymousClient;
            var (result, _) = await client.PostGqlRequest("{ orgsCache { id } }", ignoreError: true);
            result["errors"].ShouldBeNull();
            result["data"]!["orgsCache"]!.AsArray().ShouldBeEmpty();
        }

        [Fact]
        public async Task QueryOrgsCache_AsSuperAdmin_ShouldReturnOrgs()
        {
            var (responseData, responseString) = await SuperAdminClient.PostGqlRequest(
                """
                query orgsCache {
                    orgsCache {
                        id
                    }
                }
                """);

            responseData["errors"].ShouldBeNull(responseString);
            responseData["data"]["orgsCache"].AsArray().Count.ShouldBeGreaterThan(0);
        }
    }
}
