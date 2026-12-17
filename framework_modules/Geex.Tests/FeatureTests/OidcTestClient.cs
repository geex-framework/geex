using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using OpenIddict.Abstractions;
using Shouldly;

namespace Geex.Tests.FeatureTests;

internal sealed class OidcTestClient : IDisposable
{
    private const string Redirect = "https://tests.geex.tech/callback";
    private readonly string _clientId;
    private readonly string _localToken;
    private readonly string _verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    private readonly HttpClient _browser;

    private OidcTestClient(TestApplicationFactory factory, string clientId, string localToken)
    {
        _clientId = clientId;
        _localToken = localToken;
        _browser = factory.CreateClient(new()
        {
            BaseAddress = new Uri("https://tests.api.geex.tech"), AllowAutoRedirect = false
        });
    }

    public static async Task<OidcTestClient> CreateAsync(TestApplicationFactory factory, string localToken)
    {
        var clientId = $"session_{ObjectId.GenerateNewId()}";
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(
            new OpenIddictApplicationDescriptor { ClientId = clientId, RedirectUris = { new Uri(Redirect) } });
        return new OidcTestClient(factory, clientId, localToken);
    }

    public async Task<string> GetAccessTokenAsync()
    {
        var tokens = await Redeem((await Authorize(true)).ShouldNotBeNull(), false, true);
        return tokens["access_token"]!.GetValue<string>();
    }

    public async Task<string?> Authorize(bool withLocal, bool tabOnly = false)
    {
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(_verifier)));
        var url = QueryHelpers.AddQueryString("/idsvr/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = _clientId, ["redirect_uri"] = Redirect, ["response_type"] = "code",
            ["scope"] = "openid profile offline_access", ["code_challenge"] = challenge, ["code_challenge_method"] = "S256"
        });
        if (tabOnly) url = QueryHelpers.AddQueryString(url, "geex_tab_only", "1");
        using var response = await _browser.GetAsync(withLocal ? QueryHelpers.AddQueryString(url, "access_token", _localToken) : url);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var parameters = QueryHelpers.ParseQuery(response.Headers.Location!.Query);
        return parameters.TryGetValue("code", out var code) ? code.ToString() : null;
    }

    public async Task<JsonNode> Redeem(string credential, bool refresh, bool valid)
    {
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = _clientId, ["grant_type"] = refresh ? "refresh_token" : "authorization_code",
            [refresh ? "refresh_token" : "code"] = credential
        };
        if (!refresh)
        {
            fields["code_verifier"] = _verifier;
            fields["redirect_uri"] = Redirect;
        }
        using var response = await _browser.PostAsync("/idsvr/token", new FormUrlEncodedContent(fields));
        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        response.StatusCode.ShouldBe(valid ? HttpStatusCode.OK : HttpStatusCode.BadRequest, payload["error_description"]?.ToString());
        if (!valid) payload["error"]!.GetValue<string>().ShouldBe("invalid_grant");
        return payload;
    }

    public async Task Logout()
    {
        using var logout = await _browser.GetAsync("/idsvr/endsession");
        logout.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    public void Dispose() => _browser.Dispose();
}
