using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.BlobStorage.Core.Entities;
using Geex.Extensions.Messaging.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class CreateAttemptApiTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneDeliveryCreatesOneMessageEvenWhenRequestsOverlap(bool concurrent)
    {
        var title = "Delivery " + Guid.NewGuid().ToString("N");
        var attempt = Guid.NewGuid().ToString("N");
        using var client = SuperAdminClient;
        Task<JsonNode> Send() => CreateMessage(client, title, attempt);
        var results = concurrent ? await Task.WhenAll(Send(), Send()) : new[] { await Send(), await Send() };

        var ids = ReadIds(title);
        await TestExtensions.WriteBusinessEvidence(nameof(OneDeliveryCreatesOneMessageEvenWhenRequestsOverlap), new
        {
            concurrent, title, ids, results, role = "super-admin", endpoint = "/graphql/Publish"
        });
        var id = Assert.Single(ids);
        Assert.Equal(id, (string?)Assert.Single(results, r => r["errors"] == null)["data"]!["save"]!["id"]);
        AssertUnconfirmed(Assert.Single(results, r => r["errors"] != null));
    }

    [Fact]
    public async Task SeparateAttemptsAndUnmarkedRequestsCanCreateIdenticalMessages()
    {
        var title = "Intent " + Guid.NewGuid().ToString("N");
        using var client = SuperAdminClient;
        var created = new HashSet<string>();
        foreach (var attempt in new[] { Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), null, null })
        {
            var result = await CreateMessage(client, title, attempt);
            Assert.Null(result["errors"]);
            Assert.True(created.Add(result["data"]!["save"]!["id"]!.GetValue<string>()));
        }
        Assert.Equal(created.Order(), ReadIds(title).Order());
    }

    [Fact]
    public async Task AnInvalidAttemptNeverInvokesTheCreateResolver()
    {
        var title = "Invalid " + Guid.NewGuid().ToString("N");
        using var client = SuperAdminClient;
        AssertUnconfirmed(await CreateMessage(client, title, "invalid"));
        Assert.Empty(ReadIds(title));
    }

    [Fact]
    public async Task AQueryDoesNotConsumeTheAttemptOfTheFollowingWrite()
    {
        var attempt = Guid.NewGuid().ToString("N");
        using var client = SuperAdminClient;
        var probe = await Post(client, GqlEndpoint, JsonContent.Create(new { query = "{ unitOfWorkTracking }" }), attempt);
        Assert.False(probe["data"]!["unitOfWorkTracking"]!.GetValue<bool>());
        var title = "Query " + Guid.NewGuid().ToString("N");
        var created = await CreateMessage(client, title, attempt);
        Assert.Null(created["errors"]);
        Assert.Equal((string?)created["data"]!["save"]!["id"], Assert.Single(ReadIds(title)));
    }

    [Fact]
    public async Task RepeatingAnUploadLeavesOneDownloadableFile()
    {
        var attempt = Guid.NewGuid().ToString("N");
        var bytes = Guid.NewGuid().ToByteArray();
        var name = Guid.NewGuid().ToString("N") + ".txt";
        const string query = """
            mutation Upload($file: Upload!) {
              save: createBlobObject(request: { file: $file, storageType: FileSystem }) { id }
            }
            """;
        using var client = SuperAdminClient;
        client.DefaultRequestHeaders.Add("GraphQL-preflight", "1");
        Task<JsonNode> Upload()
        {
            var body = new MultipartFormDataContent();
            body.Add(new StringContent(JsonSerializer.Serialize(new { query, variables = new { file = (string?)null } })), "operations");
            body.Add(new StringContent("""{"0":["variables.file"]}"""), "map");
            body.Add(new ByteArrayContent(bytes), "0", name);
            return Post(client, GqlEndpoint, body, attempt);
        }

        var first = await Upload();
        Assert.Null(first["errors"]);
        var second = await Upload();
        using var check = RootService.CreateScope();
        var files = check.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<BlobObject>();
        var saved = Assert.Single(await files.Find(x => x.FileName == name).ToListAsync());
        Assert.Equal(saved.Id, (string?)first["data"]!["save"]!["id"]);
        AssertUnconfirmed(second);
        using var reader = SuperAdminClient;
        var options = RootService.GetRequiredService<BlobStorageModuleOptions>();
        Assert.Equal(bytes, await reader.GetByteArrayAsync(options.FileDownloadPath + "?fileId=" + saved.Id));
    }

    private string[] ReadIds(string title)
    {
        using var scope = RootService.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IUnitOfWork>()
            .Query<Message>().Where(row => row.Title == title).Select(row => row.Id).ToArray();
    }

    private static Task<JsonNode> CreateMessage(HttpClient client, string title, string? attempt)
    {
        const string query = """
            mutation Publish($title: String!) { save: createMessage(request: { text: $title }) { id } }
            """;
        return Post(client, "/graphql/Publish", JsonContent.Create(new { query, variables = new { title } }), attempt);
    }

    private static async Task<JsonNode> Post(HttpClient client, string path, HttpContent body, string? attempt)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body };
        if (attempt != null)
            request.Headers.Add("X-Geex-Create-Attempt", attempt);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    private static void AssertUnconfirmed(JsonNode result)
    {
        var error = Assert.Single(result["errors"]!.AsArray())!;
        Assert.Equal("CreateResultUnconfirmed", (string?)error["extensions"]!["code"]);
        Assert.Equal("save", (string?)Assert.Single(error["path"]!.AsArray()));
        Assert.Null(result["data"]?["save"]);
    }
}
