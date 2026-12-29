using System.Net;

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
        using var client = new HttpClient(new Reply()) { BaseAddress = new Uri("https://example.invalid") };
        var variables = new { p = "private-password" };
        var (body, text) = await client.PostGqlRequest(query, variables);
        var (request, response) = CaptureGraphQlAttribute.Protect(query, variables, text);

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
        var (request, response) = CaptureGraphQlAttribute.Protect(query, new { p = "private-password" },
            """{"data":{"alias":"private-token"}}""");
        Assert.Equal(LogRedaction.Mask, (string?)request);
        Assert.Equal(LogRedaction.Mask, (string?)response);
    }

    private sealed class Reply : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":{"login":{"userId":"warehouse-user","bearer":"private-token"}}}""")
            });
    }
}
