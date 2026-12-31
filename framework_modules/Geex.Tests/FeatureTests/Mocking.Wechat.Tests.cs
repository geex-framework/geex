using System.Net.Http.Headers;
using System.Security.Claims;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Wechat;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests;

public sealed partial class MockingApiTests
{
    [Fact]
    public async Task WechatConfirmationSignsInTheLinkedUserAndConsumesTheCodeOnce()
    {
        var openId = "wx_" + ObjectId.GenerateNewId();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var user = work.Create(new CreateUserRequest { Username = openId, Password = "Password123!".ToMd5() });
        user.UpsertLogin(WechatLoginProviders.WechatWeb, openId, [new Claim("openid", openId)]);
        await work.SaveChanges();
        using var admin = SuperAdminClient;
        var enabled = await Profile(openId, true);
        var disabled = await Profile("other_" + openId, false);

        using var visitor = AnonymousClient;
        const string origin = "https://admin.example.test";
        visitor.DefaultRequestHeaders.Add("Origin", origin);
        const string create = """
            mutation($redirect: String!) {
              createMockWechatAuthorization(request: {redirectUri: $redirect, state: "login"}) { token status }
            }
            """;
        var crossOrigin = await Reject(visitor, create, new { redirect = "https://other.example.test/callback" },
            "createMockWechatAuthorization", "VALIDATION_ERROR");
        var redirect = origin + "/callback";
        var authorization = await Execute(visitor, create, new { redirect });
        Assert.Equal("Pending", (string?)authorization["status"]);
        var token = authorization["token"]!.GetValue<string>();
        var choices = await Execute(visitor, """
            query($token: String!) { mockWechatAuthorizeProfiles(token: $token) { id } }
            """, new { token });
        Assert.Contains(choices.AsArray(), row => (string?)row!["id"] == enabled);
        Assert.DoesNotContain(choices.AsArray(), row => (string?)row!["id"] == disabled);

        const string confirm = """
            mutation($token: String!, $profileId: String!) {
              confirmMockWechatAuthorization(request: {token: $token, profileId: $profileId}) { status }
            }
            """;
        await Reject(visitor, confirm, new { token, profileId = disabled }, "confirmMockWechatAuthorization", "VALIDATION_ERROR");
        await Execute(visitor, confirm, new { token, profileId = enabled });
        const string status = """
            query($token: String!) { mockWechatAuthorizationStatus(token: $token) { status profileId code state redirectUri } }
            """;
        var confirmed = await Execute(visitor, status, new { token });
        Assert.Equal("Confirmed", (string?)confirmed["status"]);
        Assert.Equal(enabled, (string?)confirmed["profileId"]);
        Assert.Equal("login", (string?)confirmed["state"]);
        Assert.Equal(redirect, (string?)confirmed["redirectUri"]);

        var exchange = new { code = confirmed["code"]!.GetValue<string>() };
        const string resolve = """
            mutation($code: String!) {
              resolveLogin(request: {loginProvider: WechatWeb, code: $code}) { isLinked session { token } }
            }
            """;
        var login = await Execute(visitor, resolve, exchange);
        Assert.True(login["isLinked"]!.GetValue<bool>());
        using var signedIn = AnonymousClient;
        signedIn.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Local", login["session"]!["token"]!.GetValue<string>());
        var current = await Execute(signedIn, "query { currentUser { id } }");
        Assert.Equal(user.Id, (string?)current["id"]);
        var consumed = await Execute(visitor, status, new { token });
        Assert.Equal("Consumed", (string?)consumed["status"]);
        var replay = await Reject(visitor, resolve, exchange, "resolveLogin", "VALIDATION_ERROR");
        await TestExtensions.WriteBusinessEvidence(nameof(WechatConfirmationSignsInTheLinkedUserAndConsumesTheCodeOnce),
            new
            {
                crossOrigin = crossOrigin["extensions"]!["code"], enabled, disabled, choices,
                stages = new[] { authorization["status"], confirmed["status"], consumed["status"] },
                linkedUserId = user.Id, signedIn = current["id"], replay = replay["extensions"]!["code"]
            });

        async Task<string> Profile(string identity, bool active)
        {
            var profile = await Execute(admin, """
                mutation($request: CreateMockWechatProfileRequest!) { createMockWechatProfile(request: $request) { id } }
                """, new { request = new { openId = identity, nickname = identity, enabled = active } });
            return profile["id"]!.GetValue<string>();
        }
    }
}
