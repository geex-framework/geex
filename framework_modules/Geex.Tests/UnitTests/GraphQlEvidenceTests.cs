using System.Net;
using System.Text.Json;

namespace Geex.Tests.UnitTests;

public class GraphQlEvidenceTests
{
    [Fact]
    public async Task RequestAndResultRetainTheBusinessIdWithoutLoginSecrets()
    {
        const string query = """
            mutation Login($p: String!) {
                login: authenticate(request: {userIdentifier: "reader", password: $p, captchaCode: "private-code"}) {
                    userId bearer: token
                }
            }
            """;
        var reply = new Reply();
        using var client = new HttpClient(reply) { BaseAddress = new Uri("https://example.invalid") };
        var variables = new { p = "private-password" };
        var (body, text) = await client.PostGqlRequest(query, variables);
        var (request, response) = CaptureGraphQlAttribute.Protect(reply.Operations, text);

        Assert.Equal("private-token", (string?)body["data"]!["login"]!["bearer"]);
        Assert.DoesNotContain("private-", request!.ToJsonString());
        Assert.Equal(LogRedaction.Mask, (string?)request["variables"]!["p"]);
        Assert.Equal(LogRedaction.Mask, (string?)response!["data"]!["login"]!["bearer"]);
        Assert.Equal("warehouse-user", (string?)response["data"]!["login"]!["userId"]);
    }

    [Theory]
    [InlineData("query Missing {")]
    [InlineData("query One { id } query Two { alias: token }")]
    public void UnusableDocumentNeverFallsBackToTheOriginalPayload(string query)
    {
        var operations = JsonSerializer.Serialize(new { query, variables = new { p = "private-password" } });
        var (request, response) = CaptureGraphQlAttribute.Protect(operations,
            """{"data":{"alias":"private-token"}}""");
        Assert.Equal(LogRedaction.Mask, (string?)request);
        Assert.Equal(LogRedaction.Mask, (string?)response);
    }

    [Fact]
    public void NamedOperationExcludesUnselectedVariables()
    {
        const string query = """
            query Read($id: String!) { order(id: $id) { id } }
            mutation Write($p: String!) { login(password: $p) { bearer: token } }
            """;
        string Operations(string name) => JsonSerializer.Serialize(new
        {
            query, operationName = name, variables = new { id = "order-1", p = "private-password" }
        });
        var (request, _) = CaptureGraphQlAttribute.Protect(Operations("Read"), """{"data":{"order":{"id":"order-1"}}}""");
        Assert.Equal("Read", (string?)request!["operationName"]);
        Assert.Equal("order-1", (string?)request["variables"]!["id"]);
        Assert.DoesNotContain("Write", request["query"]!.GetValue<string>());
        Assert.DoesNotContain("private-", request.ToJsonString());

        var (missing, response) = CaptureGraphQlAttribute.Protect(Operations("Missing"), """{"errors":[{}]}""");
        Assert.Equal(LogRedaction.Mask, (string?)missing);
        Assert.Equal(LogRedaction.Mask, (string?)response);
    }

    [Fact]
    public async Task MultipartCapturesOnlyOperationsWithoutReadingUpload()
    {
        const string operations = """{"query":"mutation Upload($file: Upload!) { upload(file: $file) { id } }","variables":{"file":null}}""";
        using var form = new MultipartFormDataContent();
        using var stream = new MemoryStream([1, 2, 3]);
        form.Add(new StringContent(operations), "operations");
        form.Add(new StringContent("""{"0":["variables.file"]}"""), "map");
        form.Add(new StreamContent(stream), "0", "attachment.txt");
        Assert.Equal(operations, await CaptureGraphQlAttribute.ReadOperations(form, CancellationToken.None));
        Assert.Equal(0L, stream.Position);
    }

    private sealed class Reply : HttpMessageHandler
    {
        public string Operations { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Operations = await CaptureGraphQlAttribute.ReadOperations(request.Content, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":{"login":{"userId":"warehouse-user","bearer":"private-token"}}}""")
            };
        }
    }
}
