using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Geex.Tests.SchemaTests.TestEntities;
using MongoDB.Driver;
using MongoDB.Entities;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class OperationTrackingApiTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Theory]
    [InlineData("query Named { unitOfWorkTracking queryProviderTracking }")]
    [InlineData("query($include: Boolean! = true) { unitOfWorkTracking @include(if: $include) queryProviderTracking }")]
    [InlineData("{ unitOfWorkTracking queryProviderTracking }")]
    [InlineData("\n# tracking probe\nquery { unitOfWorkTracking queryProviderTracking }")]
    public async Task QueriesDisableTrackingBeforeCreatingProviders(string query)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var result = await Execute(query);
            result["data"]!["unitOfWorkTracking"]!.GetValue<bool>().ShouldBeFalse();
            result["data"]!["queryProviderTracking"]!.GetValue<bool>().ShouldBeFalse();
        }
    }

    [Fact]
    public async Task SelectedOperationControlsTrackingAndMutationPersists()
    {
        const string document = """
            query Read { unitOfWorkTracking queryProviderTracking }
            mutation Write($id: String!) { saveBatchLoadTrackingProbe(thisId: $id) }
            """;
        var marker = "tracking-" + Guid.NewGuid().ToString("N");
        var collection = DB.Collection<BatchLoadTestEntity>();
        try
        {
            long writesBefore = 0;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var read = await Execute(document, "Read");
                read["data"]!["unitOfWorkTracking"]!.GetValue<bool>().ShouldBeFalse();
                read["data"]!["queryProviderTracking"]!.GetValue<bool>().ShouldBeFalse();

                var write = await Execute(document, "Write", new { id = marker });
                write["data"]!["saveBatchLoadTrackingProbe"]!.GetValue<bool>().ShouldBeTrue();
                writesBefore = await collection.CountDocumentsAsync(entity => entity.ThisId == marker);
                writesBefore.ShouldBe(attempt + 1);
            }

            var request = new { query = document, operationName = "Missing" };
            using var invalid = await SuperAdminClient.PostAsJsonAsync("/graphql", request);
            var invalidResult = JsonNode.Parse(await invalid.Content.ReadAsStringAsync())!;
            var writesAfter = await collection.CountDocumentsAsync(entity => entity.ThisId == marker);
            // The shared recorder masks both payloads when no operation can be selected.
            await TestExtensions.WriteBusinessEvidence(nameof(SelectedOperationControlsTrackingAndMutationPersists), new
            {
                marker, writesBefore, writesAfter, role = "super-admin", endpoint = "/graphql", request,
                statusCode = (int)invalid.StatusCode, response = RedactedShape(invalidResult),
                errorDetails = (invalidResult["errors"] as JsonArray)?.Select(error => new
                {
                    hasMessage = !string.IsNullOrWhiteSpace((string?)error?["message"]),
                    extensionsType = error?["extensions"]?.GetValueKind().ToString()
                }).ToArray()
            });
            invalidResult["errors"].ShouldNotBeNull();
            invalidResult["errors"]!.AsArray().Count.ShouldBeGreaterThan(0);
            writesAfter.ShouldBe(writesBefore);
        }
        finally
        {
            await collection.DeleteManyAsync(entity => entity.ThisId == marker);
        }

        static object? RedactedShape(JsonNode? node) => node switch
        {
            JsonObject obj => obj.ToDictionary(pair => pair.Key, pair => RedactedShape(pair.Value)),
            JsonArray array => array.Select(RedactedShape).ToArray(),
            null => null,
            _ => LogRedaction.Mask
        };
    }

    private async Task<JsonNode> Execute(string query, string? operationName = null, object? variables = null)
    {
        using var response = await SuperAdminClient.PostAsJsonAsync("/graphql", new { query, operationName, variables });
        response.EnsureSuccessStatusCode();
        var result = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        result["errors"].ShouldBeNull(result.ToJsonString());
        return result;
    }
}
