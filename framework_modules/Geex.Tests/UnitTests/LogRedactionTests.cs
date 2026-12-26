using System.Linq;
using System.Text.Json.Nodes;
using HotChocolate.Language;
using Xunit;

namespace Geex.Tests.UnitTests;

public class LogRedactionTests
{
    [Fact]
    public void KeepsUsefulFieldsWithoutMutatingNestedData()
    {
        var data = new
        {
            operation = "createUser",
            items = new[] { new { name = "Alice", newPassword = "sentinel-1", captchaCode = "sentinel-2" } },
            headers = new { AUTHORIZATION = "sentinel-3", refresh_token = "sentinel-4" },
            setting = new { name = "MessagingSmsSecretKey", value = "sentinel-5" },
            callback = "https://example.test/oauth?access_token=sentinel-6&take=10"
        };
        var json = LogRedaction.Serialize(data);
        Assert.DoesNotContain("sentinel", json);
        Assert.Contains("createUser", json);
        Assert.Contains("Alice", json);
        Assert.Contains("take=10", json);
        Assert.Equal("sentinel-1", data.items[0].newPassword);
        Assert.Equal(LogRedaction.Mask, JsonNode.Parse(json)!["headers"]!.AsObject().Single(p => p.Key.Equals("authorization", System.StringComparison.OrdinalIgnoreCase)).Value!.GetValue<string>());
    }

    [Fact]
    public void ProtectsLiteralsVariableAliasesDefaultsAndFragmentResponses()
    {
        var doc = Utf8GraphQLParser.Parse("""
            mutation Example($p: String! = "sentinel-default") {
              login: authenticate(request: {
                userIdentifier: "sentinel-user",
                password: $p,
                captchaCode: "sentinel-inline",
                captchaKey: "sentinel-key"
              }) { ...Session }
            }
            fragment Session on UserSession { alias: token name: userId }
            """);
        var log = new GraphQlLogData(doc, doc.Definitions.OfType<OperationDefinitionNode>().Single());
        var request = LogRedaction.Serialize(log.Protect(new { log.Query, variables = new { p = "sentinel-password" } }));
        var response = LogRedaction.Serialize(log.Protect(new { login = new { alias = "sentinel-token", name = "Alice" } }));
        Assert.Contains("authenticate", request);
        Assert.Contains("Alice", response);
        Assert.DoesNotContain("sentinel", request + response);
        Assert.Contains("sentinel-inline", doc.ToString());
    }

    [Fact]
    public void CaptchaAndFederatedLoginCodesAreProtectedInAuditPayloads()
    {
        var doc = Utf8GraphQLParser.Parse("""
            mutation Login($ticket: String!) {
              federateAuthenticate(request: {code: $ticket}) { token }
              generateCaptcha(request: {purpose: PASSWORD_LOGIN}) { key }
            }
            """);
        var log = new GraphQlLogData(doc, doc.Definitions.OfType<OperationDefinitionNode>().Single());
        Assert.DoesNotContain("sentinel", log.ProtectJson("""{"ticket":"sentinel-ticket"}"""));
        var captcha = log.ProtectJson("""{"Key":"sentinel-key","Code":"sentinel-value","Purpose":"PasswordLogin"}""");
        Assert.DoesNotContain("sentinel", captcha);
        Assert.Contains("PasswordLogin", captcha);
    }

    [Fact]
    public void ClaimLabelsProtectOnlySensitiveValuesInVariablesLiteralsAndAliases()
    {
        var doc = Utf8GraphQLParser.Parse("""
            mutation Edit($contact: String!) {
              editUser(request:{claims:[
                {claimType:"email",claimValue:"sentinel-inline"},
                {claimType:"phone_number",claimValue:$contact},
                {claimType:"department",claimValue:"Research"}
              ]}) { claims { kind:claimType details:claimValue } details:nickname }
            }
            """);
        var log = new GraphQlLogData(doc, doc.Definitions.OfType<OperationDefinitionNode>().Single());
        var request = LogRedaction.Serialize(log.Protect(new
        {
            log.Query,
            contact = "sentinel-variable",
            request = new { claims = new[] { new { claimType = "email", claimValue = "sentinel-claim" } } }
        }));
        var result = LogRedaction.Serialize(log.Protect(new
        {
            data = new { editUser = new { details = "Visible nickname", claims = new[]
            {
                new { kind = "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress", details = "sentinel-email" },
                new { kind = "department", details = "Engineering" }
            } } },
            supplementaryClaims = new[] { new { type = "access_token", value = "sentinel-token" } }
        }));
        Assert.DoesNotContain("sentinel", result + request);
        Assert.Contains("Research", request);
        Assert.Contains("Engineering", result);
        Assert.Contains("Visible nickname", result);
        Assert.Contains(LogRedaction.Mask, result);
    }

    [Fact]
    public void DataAliasBelowTheResponseEnvelopeKeepsItsNestedAliases()
    {
        var doc = Utf8GraphQLParser.Parse("""
            query Users { data: users { items { claims { kind: claimType info: claimValue } info: nickname } } }
            """);
        var log = new GraphQlLogData(doc, doc.Definitions.OfType<OperationDefinitionNode>().Single());
        var item = new { claims = new[] { new { kind = "email", info = "sentinel-email" } }, info = "Visible nickname" };
        var result = LogRedaction.Serialize(log.Protect(new { Data = new { data = new { items = new[] { item } } } }));
        Assert.DoesNotContain("sentinel", result);
        Assert.Contains("Visible nickname", result);
    }

    [Theory]
    [InlineData("Local")]
    [InlineData("Bearer")]
    [InlineData("Basic")]
    public void AuthorizationHeaderProtectionIsStableAcrossLoggingProviders(string scheme)
    {
        var header = $"Authorization: {scheme} sentinel-token, trace=abc";
        var scrubbed = LogRedaction.Text(header);
        Assert.Equal("Authorization: [REDACTED], trace=abc", scrubbed);
        Assert.Equal(scrubbed, LogRedaction.Text(scrubbed));
        Assert.Equal("Local settings", LogRedaction.Text("Local settings"));
    }

    [Theory]
    [InlineData("Cookie")]
    [InlineData("Set-Cookie")]
    public void MasksAllCookiesOnOneHeaderLineAndKeepsTheNextHeader(string header)
    {
        var text = $"{header}: ui=sentinel-1; session=sentinel-2\r\nX-Trace-Id: abc";
        Assert.Equal($"{header}: [REDACTED]\r\nX-Trace-Id: abc", LogRedaction.Text(text));
    }

    [Theory]
    [InlineData("Bearer sentinel.token-value")]
    [InlineData("mongodb://db:sentinel@example.test/db")]
    [InlineData("callback?access_token=sentinel&take=2")]
    [InlineData("request: {\"password\":\"sentinel\"}")]
    [InlineData("captchaCode: sentinel")]
    public void ScrubsTextAtTheLogSink(string text) => Assert.DoesNotContain("sentinel", LogRedaction.Text(text));
}
