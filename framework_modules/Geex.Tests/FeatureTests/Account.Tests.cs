using System.Text.Json.Nodes;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authentication.Core.Utils;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Authentication.Wechat;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;
using Geex.Extensions.Messaging.Core.Sms;

namespace Geex.Tests.FeatureTests;

internal sealed class BeforeSessionStart : IUserSessionGuard
{
    public Func<Task>? Callback { get; set; }
    public Task BeforeStartAsync(IAuthUser user, LoginProviderEnum provider, CancellationToken cancellationToken) =>
        Callback?.Invoke() ?? Task.CompletedTask;
}

public partial class SessionsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnlinkPreventsAnInFlightExternalLoginFromRecreatingTheSession(bool federate)
    {
        var tenant = await CreateTenant();
        var id = await CreateAccount(tenant);
        var local = await Login(id, tenant);
        var external = await WechatSession(id, tenant);
        using var actor = Client(local);
        var (data, _) = await actor.PostGqlRequest(SecurityOverview);
        var link = data["data"]!["myLinkedLogins"]!.AsArray().Single()!;
        var request = new { id = link["id"]!.GetValue<string>(), password = Password };

        using var scope = RootService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var guard = scope.ServiceProvider.GetServices<IUserSessionGuard>().OfType<BeforeSessionStart>().Single();
        guard.Callback = async () =>
        {
            var (result, _) = await actor.PostGqlRequest(Unlink, new { request });
            result["data"]!["unlinkLogin"]!.GetValue<bool>().ShouldBeTrue();
        };
        var code = FakeWechatApiClient.RegisterWeb(id);
        var provider = WechatLoginProviders.WechatWeb;
        var failure = await Record.ExceptionAsync(async () =>
        {
            if (federate)
                await work.Request(new FederateAuthenticateRequest { LoginProvider = provider, Code = code });
            else
                await work.Request(new ResolveLoginRequest { LoginProvider = provider, Code = code });
            await work.SaveChanges();
        });
        (await CurrentUser(external)).ShouldBeNull();
        (await CurrentUser(local)).ShouldBe(id);
        using var read = RootService.CreateScope();
        var saved = read.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<UserLogin>().Any(x => x.Id == request.id).ShouldBeFalse();
        saved.Query<UserSession>().Any(x => x.UserId == id && x.LoginProvider == provider).ShouldBeFalse();
        Assert.IsType<global::MongoDB.Entities.Exceptions.RevisionConflictException>(failure);
    }

    [Fact]
    public async Task AccountSchemaExposesSelfServiceWithoutTokenFields()
    {
        var schema = (await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync()).Schema;
        var queries = schema.GetType<ObjectType>("Query").Fields.Select(x => x.Name.ToString()).ToArray();
        var mutations = schema.GetType<ObjectType>("Mutation").Fields.Select(x => x.Name.ToString()).ToArray();
        foreach (var name in new[] { "smsPasswordRecoveryAvailable", "mySessions", "myLinkedLogins", "myRecentLogins" })
            queries.ShouldContain(name);
        foreach (var name in new[] { "resetPasswordBySms", "revokeMySession", "unlinkLogin" })
            mutations.ShouldContain(name);
        foreach (var type in new[] { "AccountSession", "LinkedLogin", "LoginActivity" })
            schema.GetType<ObjectType>(type).Fields.ShouldNotContain(field =>
                field.Name == "token" || field.Name == "loginProviderId" || field.Name == "result" || field.Name == "variables");
    }

    private const string SecurityOverview = """
        query {
            mySessions { id loginProvider isCurrent issuedAt expiresAt }
            myLinkedLogins { id loginProvider accountSuffix }
            myRecentLogins { signedInAt loginProvider clientIp }
        }
        """;
    private const string GenerateRecovery = """
        mutation($request: SendCaptchaRequest!) { generateCaptcha(request: $request) { key } }
        """;
    private const string ResetBySms = """
        mutation($request: ResetPasswordBySmsRequest!) { resetPasswordBySms(request: $request) }
        """;
    private const string Unlink = """
        mutation($request: UnlinkLoginRequest!) { unlinkLogin(request: $request) }
        """;
    private const string Revoke = """
        mutation($id: String!) { revokeMySession(id: $id) }
        """;

    [Fact]
    public async Task AccountExpiredPersonalTokenDisappearsAndNoLongerAuthenticates()
    {
        var id = await CreateAccount();
        var login = await Login(id);
        using var scope = RootService.CreateScope();
        var services = scope.ServiceProvider;
        var uow = services.GetRequiredService<IUnitOfWork>();
        var options = services.GetRequiredService<UserTokenGenerateOptions>();
        var issued = DateTime.UtcNow.AddMinutes(-1);
        var descriptor = new GeexSecurityTokenDescriptor(id, LoginProviderEnum.PersonalAccessToken, options)
        {
            IssuedAt = issued,
            NotBefore = issued,
            Expires = issued.AddSeconds(30)
        };
        var expired = services.GetRequiredService<GeexJwtSecurityTokenHandler>().CreateEncodedJwt(descriptor);
        await uow.Query<User>().Single(x => x.Id == id).BeginSessionAsync(LoginProviderEnum.PersonalAccessToken, expired);
        await uow.SaveChanges();

        using var actor = Client(login);
        var (overview, _) = await actor.PostGqlRequest(SecurityOverview);
        var sessions = overview["data"]!["mySessions"]!.AsArray();
        sessions.Single()!["loginProvider"]!.GetValue<string>().ShouldBe("Local");
        (await CurrentUser(expired)).ShouldBeNull();
        using var oidc = await OidcTestClient.CreateAsync(factory, expired);
        (await oidc.Authorize(true)).ShouldBeNull();
        (await CurrentUser(login)).ShouldBe(id);
    }

    [Fact]
    public async Task AccountSessionListScopesHistoryAndRevokesOnlyTheSelectedToken()
    {
        using var anonymous = AnonymousClient;
        var (denied, _) = await anonymous.PostGqlRequest(SecurityOverview, ignoreError: true);
        denied["errors"].ShouldNotBeNull();
        var id = await CreateAccount();
        var token = await Login(id);
        using var actor = Client(token);
        using var other = Client(await Login(await CreateAccount()));
        var pat = await PersonalToken(token);
        var (first, _) = await actor.PostGqlRequest(SecurityOverview);
        var sessions = first["data"]!["mySessions"]!.AsArray();
        sessions.Count.ShouldBe(2);
        var current = sessions.Single(x => x!["isCurrent"]!.GetValue<bool>())!;
        current["loginProvider"]!.GetValue<string>().ShouldBe("Local");
        var personal = sessions.Single(x => !x!["isCurrent"]!.GetValue<bool>())!;
        personal["loginProvider"]!.GetValue<string>().ShouldBe("PersonalAccessToken");
        (DateTimeOffset.Parse(personal["expiresAt"]!.GetValue<string>()) -
            DateTimeOffset.Parse(personal["issuedAt"]!.GetValue<string>())).ShouldBe(TimeSpan.FromSeconds(600));
        var history = first["data"]!["myRecentLogins"]!.AsArray();
        history.Count.ShouldBe(1);
        history[0]!["loginProvider"]!.GetValue<string>().ShouldBe("Local");
        var revoke = new { id = personal["id"]!.GetValue<string>() };
        var (notMine, _) = await other.PostGqlRequest(Revoke, revoke);
        notMine["data"]!["revokeMySession"]!.GetValue<bool>().ShouldBeFalse();
        (await CurrentUser(pat)).ShouldBe(id);

        var (invalid, _) = await actor.PostGqlRequest(
            "mutation { generatePersonalAccessToken(request: { expireInSeconds: 0 }) { token } }", ignoreError: true);
        invalid["errors"].ShouldNotBeNull();
        (await CurrentUser(pat)).ShouldBe(id);
        var nextPat = await PersonalToken(token);
        (await CurrentUser(pat)).ShouldBeNull();
        var (stale, _) = await actor.PostGqlRequest(Revoke, revoke);
        stale["data"]!["revokeMySession"]!.GetValue<bool>().ShouldBeFalse();
        (await CurrentUser(nextPat)).ShouldBe(id);
        var (rotated, _) = await actor.PostGqlRequest(SecurityOverview);
        var next = rotated["data"]!["mySessions"]!.AsArray().Single(x => !x!["isCurrent"]!.GetValue<bool>())!;
        var (revoked, _) = await actor.PostGqlRequest(Revoke, new { id = next["id"]!.GetValue<string>() });
        revoked["data"]!["revokeMySession"]!.GetValue<bool>().ShouldBeTrue();
        (await CurrentUser(nextPat)).ShouldBeNull();
        (await CurrentUser(token)).ShouldBe(id);
        var (signedOut, _) = await actor.PostGqlRequest(Revoke, new { id = current["id"]!.GetValue<string>() });
        signedOut["data"]!["revokeMySession"]!.GetValue<bool>().ShouldBeTrue();
        (await CurrentUser(token)).ShouldBeNull();
    }

    [Fact]
    public async Task AccountUnlinkRequiresOwnPasswordAndRevokesWechatOnlyThenAllowsOneRebind()
    {
        var tenant = await CreateTenant();
        var id = await CreateAccount(tenant);
        var token = await Login(id, tenant);
        var pat = await PersonalToken(token);
        var wechat = await WechatSession(id, tenant);
        using var actor = Client(token);
        using var other = Client(await Login(await CreateAccount(tenant), tenant));
        var (data, _) = await actor.PostGqlRequest(SecurityOverview);
        var link = data["data"]!["myLinkedLogins"]!.AsArray().Single()!;
        link["loginProvider"]!.GetValue<string>().ShouldBe("WechatWeb");
        link["accountSuffix"]!.GetValue<string>().ShouldBe(id[^4..]);
        var request = new { id = link["id"]!.GetValue<string>(), password = Password };
        var (bad, _) = await actor.PostGqlRequest(Unlink, new { request = request with { password = "incorrect" } }, ignoreError: true);
        bad["errors"].ShouldNotBeNull();
        var (foreign, _) = await other.PostGqlRequest(Unlink, new { request }, ignoreError: true);
        foreign["errors"].ShouldNotBeNull();
        (await CurrentUser(wechat)).ShouldBe(id);
        var (unlinked, _) = await actor.PostGqlRequest(Unlink, new { request });
        unlinked["data"]!["unlinkLogin"]!.GetValue<bool>().ShouldBeTrue();
        (await CurrentUser(wechat)).ShouldBeNull();
        (await CurrentUser(token)).ShouldBe(id);
        (await CurrentUser(pat)).ShouldBe(id);
        var (empty, _) = await actor.PostGqlRequest(SecurityOverview);
        empty["data"]!["myLinkedLogins"]!.AsArray().Count.ShouldBe(0);
        using var anonymous = AnonymousClient;
        anonymous.DefaultRequestHeaders.Add("__tenant", tenant);
        const string prepare = """
            mutation($code: String!) {
                resolveLogin(request: { loginProvider: WechatWeb, code: $code, forLink: true }) { isLinked userLoginLinkToken }
            }
            """;
        const string bind = "mutation($ticket: String!) { linkLogin(request: { userLoginLinkToken: $ticket }) { token } }";
        var (loginRequired, _) = await anonymous.PostGqlRequest(prepare, new { code = FakeWechatApiClient.RegisterWeb(id) }, ignoreError: true);
        loginRequired["errors"].ShouldNotBeNull();
        var (first, _) = await actor.PostGqlRequest(prepare, new { code = FakeWechatApiClient.RegisterWeb(id) });
        var (notMine, _) = await other.PostGqlRequest(bind,
            new { ticket = first["data"]!["resolveLogin"]!["userLoginLinkToken"]!.GetValue<string>() }, ignoreError: true);
        notMine["errors"].ShouldNotBeNull();
        var (resolved, _) = await actor.PostGqlRequest(prepare, new { code = FakeWechatApiClient.RegisterWeb(id) });
        resolved["data"]!["resolveLogin"]!["isLinked"]!.GetValue<bool>().ShouldBeFalse();
        var ticket = resolved["data"]!["resolveLogin"]!["userLoginLinkToken"]!.GetValue<string>();
        var (rebound, _) = await actor.PostGqlRequest(bind, new { ticket });
        var active = rebound["data"]!["linkLogin"]!["token"]!.GetValue<string>();
        (await CurrentUser(active)).ShouldBe(id);
        var (occupied, _) = await other.PostGqlRequest(prepare, new { code = FakeWechatApiClient.RegisterWeb(id) }, ignoreError: true);
        occupied["errors"].ShouldNotBeNull();
        (await CurrentUser(active)).ShouldBe(id);
        var (replay, _) = await actor.PostGqlRequest(bind, new { ticket }, ignoreError: true);
        replay["errors"].ShouldNotBeNull();
        var (saved, _) = await actor.PostGqlRequest(SecurityOverview);
        saved["data"]!["myLinkedLogins"]!.AsArray().Count.ShouldBe(1);
        saved["data"]!["myRecentLogins"]![0]!["loginProvider"]!.GetValue<string>().ShouldBe("WechatWeb");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("disabled")]
    [InlineData("duplicate")]
    public async Task AccountSmsResetRejectsIneligibleAccountsBeforeSending(string scenario)
    {
        var phone = $"139{Random.Shared.Next(10000000, 99999999)}";
        if (scenario == "disabled") await CreateAccount(phone: phone, enabled: false);
        if (scenario == "duplicate") await CreateLegacyHostAccount(phone, duplicate: true, enabled: false);
        using var client = AnonymousClient;
        var (error, _) = await client.PostGqlRequest(GenerateRecovery, new
        {
            request = new { captchaProvider = "Sms", purpose = "PasswordReset", smsCaptchaPhoneNumber = phone }
        }, ignoreError: true);
        error["errors"]![0]!["message"]!.GetValue<string>().ShouldContain("请联系管理员");
        VirtualSmsStore.Sent.Any(x => x.Phone == phone).ShouldBeFalse();
    }

    private async Task<string> CreateLegacyHostAccount(string phone, bool duplicate, bool enabled = true)
    {
        var legacy = await CreateAccount(phone: phone, enabled: enabled);
        using var scope = RootService.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<User>();
        // Historical host documents omitted TenantCode. The unique index distinguishes them from today's empty string.
        var result = await users.UpdateOneAsync(x => x.Id == legacy, Builders<User>.Update.Unset(x => x.TenantCode));
        result.ModifiedCount.ShouldBe(1);
        if (duplicate)
        {
            var second = await CreateAccount();
            var update = await users.UpdateOneAsync(x => x.Id == second, Builders<User>.Update.Set(x => x.PhoneNumber, phone));
            update.ModifiedCount.ShouldBe(1);
        }
        return legacy;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AccountSmsResetCountsHostAccountsWithoutTenantField(bool duplicate)
    {
        var phone = $"139{Random.Shared.Next(10000000, 99999999)}";
        var legacy = await CreateLegacyHostAccount(phone, duplicate);

        using var client = AnonymousClient;
        var (response, _) = await client.PostGqlRequest(GenerateRecovery, new
        {
            request = new { captchaProvider = "Sms", purpose = "PasswordReset", smsCaptchaPhoneNumber = phone }
        }, ignoreError: true);
        if (duplicate)
        {
            response["errors"].ShouldNotBeNull();
            response["errors"]![0]!["message"]!.GetValue<string>().ShouldContain("请联系管理员");
            VirtualSmsStore.Sent.Any(x => x.Phone == phone).ShouldBeFalse();
            return;
        }

        response["errors"].ShouldBeNull();
        var (reset, _) = await client.PostGqlRequest(ResetBySms, new
        {
            request = new
            {
                phoneNumber = phone,
                captchaKey = response["data"]!["generateCaptcha"]!["key"]!.GetValue<string>(),
                captchaCode = VirtualSmsStore.Sent.Single(x => x.Phone == phone).Params.Single(),
                password = "LegacyUpdated123!".ToMd5(),
            }
        });
        reset["data"]!["resetPasswordBySms"]!.GetValue<bool>().ShouldBeTrue();
        (await CurrentUser(await Login(legacy, password: "LegacyUpdated123!".ToMd5()))).ShouldBe(legacy);
    }

    [Fact]
    public async Task AccountSmsResetChecksTenantCodeAndOneTimeProofThenRevokesEverySession()
    {
        var phone = $"139{Random.Shared.Next(10000000, 99999999)}";
        var tenant = await CreateTenant();
        var other = await CreateAccount(phone: phone);
        var id = await CreateAccount(tenant, phone);
        var token = await Login(id, tenant);
        var pat = await PersonalToken(token);
        var wechat = await WechatSession(id, tenant);
        using var client = AnonymousClient;
        client.DefaultRequestHeaders.Add("__tenant", tenant);
        var (available, _) = await client.PostGqlRequest("query { smsPasswordRecoveryAvailable }");
        available["data"]!["smsPasswordRecoveryAvailable"]!.GetValue<bool>().ShouldBeTrue();
        var (challenge, _) = await client.PostGqlRequest(GenerateRecovery, new
        {
            request = new { captchaProvider = "Sms", purpose = "PasswordReset", smsCaptchaPhoneNumber = phone }
        });
        var request = new
        {
            phoneNumber = phone,
            captchaKey = challenge["data"]!["generateCaptcha"]!["key"]!.GetValue<string>(),
            captchaCode = VirtualSmsStore.Sent.Single(x => x.Phone == phone).Params.Single(),
            password = "OtherPass456!".ToMd5(),
        };
        using var host = AnonymousClient;
        var (foreign, _) = await host.PostGqlRequest(ResetBySms, new { request }, ignoreError: true);
        foreign["errors"].ShouldNotBeNull();
        var (wrong, _) = await client.PostGqlRequest(ResetBySms, new { request = request with { captchaCode = "wrong" } }, ignoreError: true);
        wrong["errors"].ShouldNotBeNull();
        (await CurrentUser(token)).ShouldBe(id);
        var (ok, _) = await client.PostGqlRequest(ResetBySms, new { request });
        ok["data"]!["resetPasswordBySms"]!.GetValue<bool>().ShouldBeTrue();
        var (again, _) = await client.PostGqlRequest(ResetBySms, new { request }, ignoreError: true);
        again["errors"].ShouldNotBeNull();
        foreach (var old in new[] { token, pat, wechat }) (await CurrentUser(old)).ShouldBeNull();
        using var scope = RootService.CreateScope();
        var read = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        read.Query<UserSession>().Any(x => x.UserId == id).ShouldBeFalse();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        read.Query<User>().Single(x => x.Id == id).CheckPassword(Password).ShouldBeFalse();
        (await CurrentUser(await Login(id, tenant, request.password))).ShouldBe(id);
        (await CurrentUser(await Login(other))).ShouldBe(other);
    }

    [Fact]
    public async Task AccountSmsResetRejectsProofWhenPhoneAssignedToAnotherAccount()
    {
        var phone = $"139{Random.Shared.Next(10000000, 99999999)}";
        var first = await CreateAccount(phone: phone);
        var second = await CreateAccount();
        using var client = AnonymousClient;
        var (challenge, _) = await client.PostGqlRequest(GenerateRecovery, new
        {
            request = new { captchaProvider = "Sms", purpose = "PasswordReset", smsCaptchaPhoneNumber = phone }
        });
        // Each user edit is a separate admin submission. The first save releases the unique contact.
        var admin = SuperAdminClient;
        var (cleared, _) = await admin.PostGqlRequest(
            "mutation($revision: String!, $id: String!) { editUser(request: { id: $id, revision: $revision, phoneNumber: null }) { id phoneNumber } }",
            new { id = first, revision = await admin.ReadIdentityRevision("users", first) });
        cleared["data"]!["editUser"]!["id"]!.GetValue<string>().ShouldBe(first);
        cleared["data"]!["editUser"]!["phoneNumber"].ShouldBeNull();
        var (assigned, _) = await admin.PostGqlRequest(
            "mutation($revision: String!, $id: String!, $phone: String!) { editUser(request: { id: $id, revision: $revision, phoneNumber: $phone }) { id phoneNumber } }",
            new { id = second, revision = await admin.ReadIdentityRevision("users", second), phone });
        assigned["data"]!["editUser"]!["phoneNumber"]!.GetValue<string>().ShouldBe(phone);
        var (rejected, _) = await client.PostGqlRequest(ResetBySms, new
        {
            request = new
            {
                phoneNumber = phone,
                captchaKey = challenge["data"]!["generateCaptcha"]!["key"]!.GetValue<string>(),
                captchaCode = VirtualSmsStore.Sent.Single(x => x.Phone == phone).Params.Single(),
                password = "OtherPass456!".ToMd5()
            }
        }, ignoreError: true);
        rejected["errors"]![0]!["message"]!.GetValue<string>().ShouldContain("验证码");
        (await CurrentUser(await Login(first))).ShouldBe(first);
        (await CurrentUser(await Login(second))).ShouldBe(second);
    }

    [Fact]
    public async Task AccountSmsResetDetectsUnconfiguredProvider()
    {
        var credentials = ScopedService.GetRequiredService<TencentCloudSmsCredentialsProvider>();
        (await new TencentCloudSmsSender(credentials).IsAvailableAsync()).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AccountTabOnlyLoginCompletesPkceButDoesNotIssueSharedSsoCookie(bool priorCookie)
    {
        var id = await CreateAccount();
        var token = await Login(id);
        using var oidc = await OidcTestClient.CreateAsync(factory, token);
        if (priorCookie)
        {
            (await oidc.Authorize(true)).ShouldNotBeNull();
            (await oidc.Authorize(false)).ShouldNotBeNull();
        }
        var code = (await oidc.Authorize(true, tabOnly: true)).ShouldNotBeNull();
        var tokens = await oidc.Redeem(code, false, true);
        (await CurrentUser(tokens["access_token"]!.GetValue<string>(), "Bearer")).ShouldBe(id);
        (await oidc.Authorize(false)).ShouldBeNull();
        var refreshed = await oidc.Redeem(tokens["refresh_token"]!.GetValue<string>(), true, true);
        (await CurrentUser(refreshed["access_token"]!.GetValue<string>(), "Bearer")).ShouldBe(id);
        (await oidc.Authorize(false)).ShouldBeNull();
    }
}
