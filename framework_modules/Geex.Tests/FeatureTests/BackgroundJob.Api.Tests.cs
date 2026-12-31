using Geex.Extensions.Identity.Core.Entities;
using System.Net;
using System.Net.Http.Json;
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
        public async Task HistoryPageRetrievesAnOlderFailureForTheSelectedJob()
        {
            var name = "History_" + Guid.NewGuid().ToString("N");
            using var scope = RootService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var state = work.Attach(new JobState { JobName = name, Cron = "* * * * * *" });
            var start = DateTimeOffset.UtcNow.AddHours(-1);
            for (var i = 0; i <= 10; i++)
                work.Attach(new JobExecutionHistory
                {
                    JobName = name, ExecutionStartTime = start.AddMinutes(i),
                    IsSuccess = i > 0, Message = i == 0 ? "First run failed\nDetailed diagnostic" : null
                });
            work.Attach(new JobExecutionHistory { JobName = name + "_other", ExecutionStartTime = start.AddMinutes(1), IsSuccess = true });
            await work.SaveChanges();

            const string query = """
                query ($id: String!, $skip: Int, $take: Int) {
                    jobState(skip: 0, take: 1, filter: {id: {eq: $id}}) {
                        items { id executionHistories(skip: $skip, take: $take) {
                            totalCount items { jobName isSuccess message }
                        } }
                    }
                }
                """;
            var client = SuperAdminClient;
            var (first, _) = await client.PostGqlRequest(query, new { id = state.Id, skip = 0, take = 10 });
            var page = Assert.Single(first["data"]!["jobState"]!["items"]!.AsArray())!["executionHistories"]!;
            Assert.Equal(11, page["totalCount"]!.GetValue<int>());
            Assert.Equal(10, page["items"]!.AsArray().Count);
            Assert.All(page["items"]!.AsArray(), item => Assert.True(item!["isSuccess"]!.GetValue<bool>()));
            var (second, _) = await client.PostGqlRequest(query, new { id = state.Id, skip = 10, take = 10 });
            var stateRow = Assert.Single(second["data"]!["jobState"]!["items"]!.AsArray())!;
            Assert.Equal(state.Id, stateRow["id"]!.GetValue<string>());
            var failure = Assert.Single(stateRow["executionHistories"]!["items"]!.AsArray())!;
            Assert.Equal(name, failure["jobName"]!.GetValue<string>());
            Assert.False(failure["isSuccess"]!.GetValue<bool>());
            Assert.Equal("First run failed", failure["message"]!.GetValue<string>());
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
                var user = uow.Create(new CreateUserRequest
                {
                    Username = username, Nickname = username, Password = "TestReader123!",
                    IsEnable = true, RoleIds = [], Organizations = []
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

            using var anonymous = AnonymousClient;
            await AssertDenied(anonymous, HttpStatusCode.Unauthorized);
            using var client = UserClient(username);
            await AssertDenied(client, HttpStatusCode.Forbidden);

            var permission = BackgroundJobPermission.QueryJobStates.Value;
            Assert.Equal("BackgroundJob_query_jobState", permission);
            await SaveUserPermissions(userId, BackgroundJobPermission.QueryJobStates);
            var (allowed, _) = await client.PostGqlRequest(query, new { jobName });
            Assert.Null(allowed["errors"]);
            var item = Assert.Single(allowed["data"]!["jobState"]!["items"]!.AsArray());
            item!["jobName"]!.GetValue<string>().ShouldBe(jobName);
            var history = Assert.Single(item["executionHistories"]!["items"]!.AsArray());
            Assert.Equal(jobName, history!["jobName"]!.GetValue<string>());
            Assert.True(history["isSuccess"]!.GetValue<bool>());

            await SaveUserPermissions(userId);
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
                                        items { jobName  isSuccess }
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
            }
        }
    }
}
