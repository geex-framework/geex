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
