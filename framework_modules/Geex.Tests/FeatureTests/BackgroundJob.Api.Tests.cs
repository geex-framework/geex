using System.Net;
using System.Net.Http.Json;
using Geex.Extensions.Authorization;
using Geex.Extensions.BackgroundJob;
using Geex.Extensions.BackgroundJob.Gql.Types;
using Geex.Extensions.Identity.Requests;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Geex.Tests.FeatureTests
{
    [Collection(nameof(TestsCollection))]
    public class BackgroundJobApiTests : TestsBase
    {
        public BackgroundJobApiTests(TestApplicationFactory factory) : base(factory)
        {
        }

        [Fact]
        public async Task QueryJobStateShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;
            var query = """
                        query {
                            jobState(skip: 0, take: 10) {
                                items { id jobName lastExecutionTime }
                                pageInfo { hasPreviousPage hasNextPage }
                                totalCount
                            }
                        }
                        """;

            await Task.Delay(1500);

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query);

            // Assert
            int totalCount = responseData["data"]["jobState"]["totalCount"].GetValue<int>();
            totalCount.ShouldBeGreaterThan(0);

            var items = responseData["data"]["jobState"]["items"].AsArray();
            items.Any(item => (string)item["jobName"] == nameof(TestStatefulCronJob)).ShouldBeTrue();
        }

        [Fact]
        public async Task JobStateHistoryRequiresTheBackgroundJobQueryPermission()
        {
            var username = "job_reader_" + Guid.NewGuid().ToString("N");
            var jobName = "JobPermissions_" + username;
            string userId;
            using (var scope = RootService.CreateScope())
            {
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var user = await uow.Request(new CreateUserRequest
                {
                    Username = username, Nickname = username, Password = "TestReader123!",
                    IsEnable = true, RoleIds = [], OrgCodes = []
                });
                uow.Attach(new JobState { JobName = jobName, Cron = "* * * * * *" });
                uow.Attach(new JobExecutionHistory
                {
                    JobName = jobName,
                    ExecutionStartTime = DateTimeOffset.UtcNow,
                    IsSuccess = true
                });
                await uow.SaveChanges();
                userId = user.Id;
            }

            const string query = """
                query ($jobName: String!) {
                  jobState(skip: 0, take: 1, filter: {jobName: {eq: $jobName}}) {
                    items { jobName executionHistories { items { jobName isSuccess } } }
                  }
                }
                """;
            async Task AssertDenied(HttpClient client, HttpStatusCode status)
            {
                using var response = await client.PostAsJsonAsync("/graphql", new { query, variables = new { jobName } });
                Assert.Equal(status, response.StatusCode);
                var (denied, _) = await response.ParseGraphQLResponse(ignoreError: true);
                Assert.Contains(denied["errors"]!.AsArray(), error =>
                    error?["extensions"]?["code"]?.GetValue<string>() is "AUTH_NOT_AUTHORIZED" or "AUTH_NOT_AUTHENTICATED");
                Assert.Null(denied["data"]?["jobState"]);
            }

            async Task SetPermissions(params string[] permissions)
            {
                using var scope = RootService.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IRbacEnforcer>().SetPermissionsAsync(userId, permissions);
                await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChanges();
            }

            using var anonymous = AnonymousClient;
            await AssertDenied(anonymous, HttpStatusCode.Unauthorized);
            using var client = UserClient(username);
            await AssertDenied(client, HttpStatusCode.Forbidden);

            var permission = BackgroundJobPermission.QueryJobStates.Value;
            Assert.Equal("BackgroundJob_query_jobState", permission);
            await SetPermissions(permission);
            var (allowed, _) = await client.PostGqlRequest(query, new { jobName });
            Assert.Null(allowed["errors"]);
            var item = Assert.Single(allowed["data"]!["jobState"]!["items"]!.AsArray());
            item!["jobName"]!.GetValue<string>().ShouldBe(jobName);
            var history = Assert.Single(item["executionHistories"]!["items"]!.AsArray());
            Assert.Equal(jobName, history!["jobName"]!.GetValue<string>());
            Assert.True(history["isSuccess"]!.GetValue<bool>());

            await SetPermissions();
            await AssertDenied(client, HttpStatusCode.Forbidden);
        }

        [Fact]
        public async Task FilterJobStateByJobNameShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;

            var query = """
                        query($jobName: String!) {
                            jobState(skip: 0, take: 10, filter: { jobName: { eq: $jobName } }) {
                                items { id jobName }
                                totalCount
                            }
                        }
                        """;
            await Task.Delay(1500);

            // Act
            var (responseData, responseString) =
                await client.PostGqlRequest(query, new { jobName = nameof(TestStatefulCronJob) });

            // Assert
            var items = responseData["data"]["jobState"]["items"].AsArray();
            items.Count.ShouldBeGreaterThan(0);

            foreach (var item in items)
            {
                ((string)item["jobName"]).ShouldBe(nameof(TestStatefulCronJob));
            }
        }

        [Fact]
        public async Task QueryJobExecutionHistoryShouldWork()
        {
            // Arrange
            var client = this.SuperAdminClient;

            var query = """
                        query($jobName: String!) {
                            jobState(skip: 0, take: 10, filter: { jobName: { eq: $jobName } }) {
                                items { id jobName executionHistories {
                                        items { jobName  isSuccess jobGroup }
                                    }
                                }
                                totalCount
                            }
                        }
                        """;

            await Task.Delay(1500);

            // Act
            var (responseData, responseString) =
                await client.PostGqlRequest(query, new { jobName = nameof(TestStatefulCronJob) });

            // Assert
            var items = responseData["data"]["jobState"]["items"][0]["executionHistories"]["items"].AsArray();
            items.Count.ShouldBeGreaterThan(0);

            // Verify all items belong to our test job
            foreach (var item in items)
            {
                ((string)item["jobName"]).ShouldBe(nameof(TestStatefulCronJob));
                ((bool)item["isSuccess"]).ShouldBe(true);
                ((string)item["jobGroup"]).ShouldBe(typeof(TestStatefulCronJob).Namespace);
            }
        }

        [Fact]
        public async Task QueryJobStateAsAnonymousShouldBeRejected()
        {
            // Arrange
            var client = this.AnonymousClient;
            var query = """
                        query {
                            jobState(skip: 0, take: 10) {
                                items { id jobName }
                            }
                        }
                        """;

            // Act
            var (responseData, responseString) = await client.PostGqlRequest(query, ignoreError: true);

            // Assert
            responseData["errors"].ShouldNotBeNull();
            var errorCode = (string)responseData["errors"][0]["extensions"]["code"];
            (errorCode == "AUTH_NOT_AUTHENTICATED" || errorCode == "AUTH_NOT_AUTHORIZED").ShouldBeTrue();
        }
    }
}
