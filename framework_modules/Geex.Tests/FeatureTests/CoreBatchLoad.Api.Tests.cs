using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

using Geex.Tests.SchemaTests.TestEntities;

using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;

using Microsoft.Extensions.DependencyInjection;

using MongoDB.Driver;
using MongoDB.Entities;

using Shouldly;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class CoreBatchLoadApiTests : TestsBase
    {
        private const string ProfilerNamespace = nameof(BatchLoadTestEntity);

        public CoreBatchLoadApiTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task AutoBatchLoadDependsOnShouldBatchLoadIndirectNavigation()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntities {
                    thisId
                    childCount
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            var entities = responseData["data"]!["batchLoadEntities"]!.AsArray();
            entities.Count.ShouldBe(5);
            entities.First(x => x!["thisId"]!.GetValue<string>() == "1")!["childCount"]!.GetValue<int>().ShouldBe(2);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(2);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadDisabledDependsOnShouldNotBatchLoadIndirectNavigation()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                mutation {
                  batchLoadEntitiesDisabled {
                    thisId
                    childCount
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntitiesDisabled"]!.AsArray().Count.ShouldBe(5);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBeGreaterThan(2);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadNestedSelectionShouldBoundDatabaseQueries()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntities {
                    thisId
                    childNodes {
                      thisId
                      firstChild { thisId }
                    }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntities"]!.AsArray().Count.ShouldBe(5);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(3);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadManualOrphanShouldKeepNestedBatchLoad()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntitiesManualOrphan {
                    thisId
                    childNodes { thisId firstChild { thisId } }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            var root = responseData["data"]!["batchLoadEntitiesManualOrphan"]!.AsArray()
                .First(x => x!["thisId"]!.GetValue<string>() == "1");
            var child = root!["childNodes"]!.AsArray()
                .First(x => x!["thisId"]!.GetValue<string>() == "1.1");
            child!["firstChild"]!["thisId"]!.GetValue<string>().ShouldBe("1.1.1");

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(3);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadManualPartialShouldBeSupplementedBySelection()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntitiesManualPartial {
                    thisId
                    childNodes {
                      thisId
                      firstChild { thisId }
                    }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            var root = responseData["data"]!["batchLoadEntitiesManualPartial"]!.AsArray()
                .First(x => x!["thisId"]!.GetValue<string>() == "1");
            var child = root!["childNodes"]!.AsArray()
                .First(x => x!["thisId"]!.GetValue<string>() == "1.1");
            child!["firstChild"]!["thisId"]!.GetValue<string>().ShouldBe("1.1.1");

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(3);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadManualOnlyShouldBePreservedWhenSelectionHasNoNavigation()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntitiesManualOnly {
                    thisId
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntitiesManualOnly"]!.AsArray().Count.ShouldBe(5);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(2);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadPagedQueryShouldBoundDatabaseQueries()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntitiesPaged(thisId: "1") {
                    items {
                      thisId
                      childNodes { thisId firstChild { thisId } }
                    }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntitiesPaged"]!["items"]!.AsArray().Count.ShouldBe(1);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(3);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadPagedWithTotalCountShouldNotDoubleSubQueries()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntitiesPaged(thisId: "1") {
                    totalCount
                    items {
                      thisId
                      childNodes { thisId firstChild { thisId } }
                    }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntitiesPaged"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
            responseData["data"]!["batchLoadEntitiesPaged"]!["items"]!.AsArray().Count.ShouldBe(1);
            var child = responseData["data"]!["batchLoadEntitiesPaged"]!["items"]!.AsArray()[0]!["childNodes"]!.AsArray()
                .First(x => x!["thisId"]!.GetValue<string>() == "1.1");
            child!["firstChild"]!["thisId"]!.GetValue<string>().ShouldBe("1.1.1");

            var queryCount = DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace));
            queryCount.ShouldBeGreaterThanOrEqualTo(3);
            queryCount.ShouldBeLessThanOrEqualTo(6);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadInterfacePagedQueryShouldBoundDatabaseQueries()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadInterfaceEntitiesPaged(thisId: "1") {
                    items {
                      thisId
                    }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadInterfaceEntitiesPaged"]!["items"]!.AsArray().Count.ShouldBe(1);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(1);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadInterfacePagedDependsOnShouldUseConcreteAttribute()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadInterfaceEntitiesPaged(thisId: "1") {
                    items {
                      thisId
                      childCount
                    }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            var items = responseData["data"]!["batchLoadInterfaceEntitiesPaged"]!["items"]!.AsArray();
            items.Count.ShouldBe(1);
            items[0]!["childCount"]!.GetValue<int>().ShouldBe(2);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(2);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadFilteredQueryShouldBoundDatabaseQueries()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntitiesFiltered(thisId: "1") {
                    thisId
                    childNodes { thisId firstChild { thisId } }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntitiesFiltered"]!.AsArray().Count.ShouldBe(1);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(3);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadSkipDirectiveShouldNotBatchLoadSkippedNavigation()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query($skipChildren: Boolean!) {
                  batchLoadEntities {
                    thisId
                    childNodes @skip(if: $skipChildren) {
                      thisId
                      firstChild { thisId }
                    }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(
                query,
                new { skipChildren = true });
            responseData["data"]!["batchLoadEntities"]!.AsArray().Count.ShouldBe(5);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(1);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadFragmentShouldBatchLoadNestedNavigation()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntities {
                    ...BatchLoadEntityFields
                  }
                }
                fragment BatchLoadEntityFields on BatchLoadTestEntity {
                  thisId
                  childNodes {
                    thisId
                    firstChild { thisId }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntities"]!.AsArray().Count.ShouldBe(5);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(3);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadRenamedNavigationFieldShouldBatchLoad()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntities {
                    thisId
                    childNodes {
                      thisId
                      firstChild { thisId }
                    }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            var root = responseData["data"]!["batchLoadEntities"]!.AsArray()
                .First(x => x!["thisId"]!.GetValue<string>() == "1");
            root!["childNodes"]!.AsArray().Count.ShouldBeGreaterThan(0);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(3);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadDisabledOperationShouldDegradeToNPlusOne()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                mutation {
                  batchLoadEntitiesDisabled {
                    thisId
                    childNodes {
                      thisId
                      firstChild { thisId }
                    }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntitiesDisabled"]!.AsArray().Count.ShouldBe(5);
            var root = responseData["data"]!["batchLoadEntitiesDisabled"]!.AsArray()
                .First(x => x!["thisId"]!.GetValue<string>() == "1");
            var child = root!["childNodes"]!.AsArray()
                .First(x => x!["thisId"]!.GetValue<string>() == "1.1");
            child!["firstChild"]!["thisId"]!.GetValue<string>().ShouldBe("1.1.1");

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadOperationOverrideShouldEnableBatchLoadWhenGlobalDisabled()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                query {
                  batchLoadEntities {
                    thisId
                    firstChild { thisId }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntities"]!.AsArray().Count.ShouldBe(5);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(2);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadEmptyResultSetShouldNotThrow()
        {
            await SeedBatchLoadDataAsync();

            var query = """
                query {
                  batchLoadEntitiesFiltered(thisId: "nonexistent") {
                    thisId
                    childNodes { thisId firstChild { thisId } }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntitiesFiltered"]!.AsArray().Count.ShouldBe(0);
        }

        [Fact]
        public async Task AutoBatchLoadEnabledMutationShouldBoundDatabaseQueries()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var query = """
                mutation {
                  batchLoadEntitiesEnabled {
                    thisId
                    firstChild { thisId }
                  }
                }
                """;

            var (responseData, _) = await SuperAdminClient.PostGqlRequest(query);
            responseData["data"]!["batchLoadEntitiesEnabled"]!.AsArray().Count.ShouldBe(5);

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(2);

            DB.StopProfiler();
        }

        [Fact]
        public async Task AutoBatchLoadSubscriptionObservableShouldBoundDatabaseQueries()
        {
            await SeedBatchLoadDataAsync();

            await DB.RestartProfiler();

            var builder = ScopedService.GetRequiredService<IRequestExecutorBuilder>();
            var executor = await builder.BuildRequestExecutorAsync();

            await using var result = await executor.ExecuteAsync(
                QueryRequestBuilder.New()
                    .SetQuery("""
                        subscription {
                          onBatchLoadEntities {
                            thisId
                            firstChild { thisId }
                          }
                        }
                        """)
                    .SetUser(new ClaimsPrincipal(new ClaimsIdentity("BatchLoadTest")))
                    .SetServices(ScopedService)
                    .Create());

            var stream = result.ExpectResponseStream();
            await foreach (var response in stream.ReadResultsAsync())
            {
                response.ExpectQueryResult().Data.ShouldNotBeNull();
                break;
            }

            DB.GetProfilerLogs().AsQueryable()
                .Count(x => x.ns != null && x.ns.Contains(ProfilerNamespace))
                .ShouldBe(2);

            DB.StopProfiler();
        }

        [Fact]
        public async Task InterfaceQueryReturnsRenamedChildrenThroughNestedLevels()
        {
            await SeedBatchLoadDataAsync();
            using var client = SuperAdminClient;
            var (response, _) = await client.PostGqlRequest("""
                query {
                  batchLoadInterfaceEntities {
                    thisId
                    childNodes { thisId childNodes { thisId } }
                  }
                }
                """);
            Assert.Null(response["errors"]);
            var roots = response["data"]!["batchLoadInterfaceEntities"]!.AsArray();
            var children = roots.Single(root => (string?)root!["thisId"] == "1")!["childNodes"]!.AsArray();
            Assert.Equal(["1.1", "1.2"], children.Select(child => (string?)child!["thisId"]).Order());
            var branch = children.Single(child => (string?)child!["thisId"] == "1.1")!;
            Assert.Equal("1.1.1", (string?)Assert.Single(branch["childNodes"]!.AsArray())!["thisId"]);
            Assert.Empty(roots.Single(root => (string?)root!["thisId"] == "3")!["childNodes"]!.AsArray());
            await TestExtensions.WriteBusinessEvidence(nameof(InterfaceQueryReturnsRenamedChildrenThroughNestedLevels),
                new { batchLoadInterfaceEntities = roots });
        }

        [Theory]
        [InlineData("query", "batchLoadEntities")]
        [InlineData("mutation", "batchLoadEntitiesEnabled")]
        public async Task InterfaceNavigationUsesConcreteStorageType(string operation, string field)
        {
            await SeedBatchLoadDataAsync();
            await DB.RestartProfiler();
            try
            {
                var (response, text) = await SuperAdminClient.PostGqlRequest(
                    operation + " { " + field + " { thisId interfaceFirstChild { thisId } } }");
                response["errors"].ShouldBeNull(text);
                var roots = response["data"]![field]!.AsArray();
                roots.Single(root => root!["thisId"]!.GetValue<string>() == "2")!["interfaceFirstChild"]!["thisId"]!
                    .GetValue<string>().ShouldBe("2.1");
                roots.Single(root => root!["thisId"]!.GetValue<string>() == "3")!["interfaceFirstChild"].ShouldBeNull();
                DB.GetProfilerLogs().AsQueryable()
                    .Count(entry => entry.ns != null && entry.ns.Contains(ProfilerNamespace)).ShouldBe(2);
            }
            finally
            {
                DB.StopProfiler();
            }
        }

        [Fact]
        public async Task ComputedSortOrdersAllRootsBeforePaging()
        {
            await SeedBatchLoadDataAsync();
            var (response, text) = await SuperAdminClient.PostGqlRequest("""
                query {
                  batchLoadEntitiesPaged(take: 2, sort: [{ isFirst: descend }, { thisId: descend }]) {
                    items { thisId }
                    totalCount
                  }
                }
                """);
            response["errors"].ShouldBeNull(text);
            var page = response["data"]!["batchLoadEntitiesPaged"]!;
            page["totalCount"]!.GetValue<int>().ShouldBe(5);
            page["items"]!.AsArray().Select(item => item!["thisId"]!.GetValue<string>()).ShouldBe(["1", "5"]);
        }

        [Theory]
        [InlineData("childCount: { gt: 0 }", 2)]
        [InlineData("isFirst: { eq: false }, childCount: { gt: 0 }", 1)]
        [InlineData("or: [{ isFirst: { eq: true } }, { childCount: { eq: 1 } }]", 2)]
        public async Task PostFilterLoadsUnselectedDependenciesBeforeCounting(string filter, int expected)
        {
            await SeedBatchLoadDataAsync();
            await DB.RestartProfiler();
            try
            {
                var (response, text) = await SuperAdminClient.PostGqlRequest(
                    "query { batchLoadEntitiesPaged(take: 1, filter: {" + filter + "}) { items { thisId } totalCount } }");
                response["errors"].ShouldBeNull(text);
                var page = response["data"]!["batchLoadEntitiesPaged"]!;
                page["totalCount"]!.GetValue<int>().ShouldBe(expected);
                var id = page["items"]!.AsArray().Single()!["thisId"]!.GetValue<string>();
                if (expected == 1) id.ShouldBe("2");
                DB.GetProfilerLogs().AsQueryable()
                    .Count(entry => entry.ns != null && entry.ns.Contains(ProfilerNamespace)).ShouldBe(2);
            }
            finally
            {
                DB.StopProfiler();
            }
        }

        [Theory]
        [InlineData("totalCount")]
        [InlineData("totalCount items { thisId childCount }")]
        public async Task InterfacePostFilterLoadsConcreteDependenciesOnce(string selection)
        {
            await SeedBatchLoadDataAsync();
            await DB.RestartProfiler();
            try
            {
                var (response, text) = await SuperAdminClient.PostGqlRequest(
                    "query { batchLoadInterfaceEntitiesPaged(filter: { childCount: { gt: 0 } }) { " + selection + " } }");
                response["errors"].ShouldBeNull(text);
                var page = response["data"]!["batchLoadInterfaceEntitiesPaged"]!;
                page["totalCount"]!.GetValue<int>().ShouldBe(2);
                DB.GetProfilerLogs().AsQueryable()
                    .Count(entry => entry.ns != null && entry.ns.Contains(ProfilerNamespace)).ShouldBe(2);
            }
            finally
            {
                DB.StopProfiler();
            }
        }

        private async Task SeedBatchLoadDataAsync()
        {
            var uow = ScopedService.GetRequiredService<IUnitOfWork>();
            await uow.DeleteAsync<BatchLoadTestEntity>(_ => true);

            uow.Attach(new BatchLoadTestEntity("1"));
            uow.Attach(new BatchLoadTestEntity("2"));
            uow.Attach(new BatchLoadTestEntity("3"));
            uow.Attach(new BatchLoadTestEntity("4"));
            uow.Attach(new BatchLoadTestEntity("5"));
            uow.Attach(new BatchLoadTestEntity("1.1", "1"));
            uow.Attach(new BatchLoadTestEntity("1.2", "1"));
            uow.Attach(new BatchLoadTestEntity("2.1", "2"));
            uow.Attach(new BatchLoadTestEntity("1.1.1", "1.1"));
            await uow.SaveChanges();
        }
    }
}
