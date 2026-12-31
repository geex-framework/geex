using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authentication.Core.Utils;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Authentication.Wechat;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Requests.MultiTenant;
using Geex.Extensions.MultiTenant.Core;
using Geex.MultiTenant;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public partial class SessionsTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static readonly string Password = "Password123!".ToMd5();

    [Theory]
    [InlineData("replaced")]
    [InlineData("wechat-tenant-disabled")]
    [InlineData("graphql-logout")]
    [InlineData("oidc-logout")]
    public async Task OidcLogin_RefreshesUntilRevocationThenRejectsCookieCodeAndBearer(string revoke)
    {
        var tenant = await CreateTenant();
        var id = await CreateAccount(tenant);
        var wechat = revoke == "wechat-tenant-disabled";
        var local = wechat ? await WechatSession(id, tenant) : await Login(id, tenant);
        using var oidc = await OidcTestClient.CreateAsync(factory, local);
        var first = await oidc.Redeem((await oidc.Authorize(true)).ShouldNotBeNull(), false, true);
        var refreshed = await oidc.Redeem(first["refresh_token"]!.GetValue<string>(), true, true);
        var bearer = refreshed["access_token"]!.GetValue<string>();
        (await CurrentUser(bearer, "Bearer")).ShouldBe(id);
        (await CurrentUser(bearer)).ShouldBeNull();
        using var bearerClient = Client(bearer, "Bearer");
        using var profileResponse = await bearerClient.GetAsync("/idsvr/userinfo");
        profileResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var profile = JsonNode.Parse(await profileResponse.Content.ReadAsStringAsync())!;
        profile["sub"]!.GetValue<string>().ShouldBe(id);
        profile["login_provider"]!.GetValue<string>().ShouldBe(wechat ? "WechatWeb" : "Local");
        profile["geex_session"].ShouldBeNull();
        var unusedCode = (await oidc.Authorize(false)).ShouldNotBeNull();
        string? latest = null;
        switch (revoke)
        {
            case "replaced":
                latest = await Login(id, tenant);
                break;
            case "wechat-tenant-disabled":
                var uow = ScopedService.GetRequiredService<IUnitOfWork>();
                await uow.Request(new SetTenantAvailabilityRequest(tenant, false, TenantImpact.Read(uow, tenant).Version));
                await uow.SaveChanges();
                break;
            case "graphql-logout":
                var (result, _) = await bearerClient.PostGqlRequest("mutation { cancelAuthentication }");
                result["data"]!["cancelAuthentication"]!.GetValue<bool>().ShouldBeTrue();
                break;
            case "oidc-logout":
                await oidc.Logout();
                break;
        }
        (await CurrentUser(local)).ShouldBeNull();
        (await CurrentUser(bearer, "Bearer")).ShouldBeNull();
        using var staleProfile = await bearerClient.GetAsync("/idsvr/userinfo");
        staleProfile.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, staleProfile.Headers.WwwAuthenticate.ToString());
        staleProfile.Headers.WwwAuthenticate.ToString().ShouldContain("invalid_token");
        (await oidc.Authorize(false)).ShouldBeNull();
        await oidc.Redeem(unusedCode, false, false);
        await oidc.Redeem(refreshed["refresh_token"]!.GetValue<string>(), true, false);
        if (latest != null) (await CurrentUser(latest)).ShouldBe(id);
    }

    [Fact]
    public async Task PersonalTokenUsesTheRestoredUserAfterTemporaryIdentityChanges()
    {
        var owner = await CreateAccount();
        var other = await CreateAccount();
        using var scope = RootService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        var original = actor.UserId;
        using (actor.Change(owner))
        {
            actor.User!.Id.ShouldBe(owner);
            using (actor.Change(other))
            {
                actor.User!.Id.ShouldBe(other);
            }

            actor.UserId.ShouldBe(owner);
            var pat = await uow.Request(new GeneratePersonalAccessTokenRequest(600));
            pat.UserId.ShouldBe(owner);
            await uow.SaveChanges();
            (await CurrentUser(pat.Token)).ShouldBe(owner);
        }

        actor.UserId.ShouldBe(original);
        actor.User?.Id.ShouldBe(original);
    }

    [Fact]
    public void JwtDescriptor_UsesOneInstantForIssueAndValidity()
    {
        var options = ScopedService.GetRequiredService<UserTokenGenerateOptions>();
        var descriptor = new GeexSecurityTokenDescriptor(GeexConstants.SuperAdminId, LoginProviderEnum.Local, options);
        descriptor.IssuedAt.ShouldNotBeNull();
        descriptor.NotBefore.ShouldBe(descriptor.IssuedAt);
        descriptor.Expires.ShouldBe(descriptor.IssuedAt + options.Expires);
    }

    [Fact]
    public async Task SessionVersions_AreNotPublicGraphqlFields()
    {
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        foreach (var type in new[] { "User", "UserSession", "Tenant" })
        {
            var fields = executor.Schema.GetType<ObjectType>(type).Fields.Select(x => x.Name.ToString()).ToList();
            fields.ShouldNotContain("userStamp");
            fields.ShouldNotContain("tenantStamp");
            fields.ShouldNotContain("sessionStamp");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentLogins_KeepOnlyLastTokenAndOneLocalBinding(bool alreadySignedIn)
    {
        var id = await CreateAccount();
        if (alreadySignedIn) await Login(id);
        const int count = 6;
        var remaining = count;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string> Authenticate()
        {
            using var scope = RootService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.Query<UserLogin>().Where(x => x.UserId == id).ToList().Count.ShouldBe(alreadySignedIn ? 1 : 0);
            uow.Query<UserSession>().Where(x => x.UserId == id).ToList().Count.ShouldBe(alreadySignedIn ? 1 : 0);
            if (Interlocked.Decrement(ref remaining) == 0) ready.SetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var session = await uow.Request(new AuthenticateRequest { UserIdentifier = id, Password = Password });
            await uow.SaveChanges();
            return session.Token;
        }
        var tokens = await Task.WhenAll(Enumerable.Range(0, count).Select(_ => Authenticate()));
        tokens.Distinct().Count().ShouldBe(count);
        using var check = RootService.CreateScope();
        var read = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        read.Query<UserLogin>().Single(x => x.UserId == id && x.LoginProvider == LoginProviderEnum.Local)
            .LoginProviderId.ShouldBe(id);
        var active = read.Query<UserSession>().Single(x => x.UserId == id);
        tokens.ShouldContain(active.Token);
        foreach (var token in tokens) (await CurrentUser(token)).ShouldBe(token == active.Token ? id : null);
    }

    [Fact]
    public async Task CancelledLocalToken_CannotBeExchangedForNewLogin()
    {
        var id = await CreateAccount();
        var token = await Login(id);
        using var client = Client(token);
        var (result, _) = await client.PostGqlRequest("mutation { cancelAuthentication }");
        result["data"]!["cancelAuthentication"]!.GetValue<bool>().ShouldBeTrue();
        using var scope = RootService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await Should.ThrowAsync<BusinessException>(() => uow.Request(new FederateAuthenticateRequest
            { LoginProvider = LoginProviderEnum.Local, Code = token }));
        await Should.ThrowAsync<BusinessException>(() => uow.Request(new ResolveLoginRequest
            { LoginProvider = LoginProviderEnum.Local, Code = token }));
        uow.Query<UserSession>().Any(x => x.UserId == id).ShouldBeFalse();
    }

    [Fact]
    public async Task RolledBackLogin_PreservesTheCommittedSession()
    {
        var id = await CreateAccount();
        var active = await Login(id);
        (await CurrentUser(active)).ShouldBe(id);
        using var scope = RootService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await using var transaction = uow.StartExplicitTransaction();
        var pending = await uow.Request(new AuthenticateRequest { UserIdentifier = id, Password = Password });
        await uow.SaveChanges();
        (await CurrentUser(active)).ShouldBe(id);
        (await CurrentUser(pending.Token)).ShouldBeNull();
        await uow.DbContext.AbortTransactionAsync();
        (await CurrentUser(active)).ShouldBe(id);
        (await CurrentUser(pending.Token)).ShouldBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PasswordChange_RevokesAllProviders(bool resetByAdmin)
    {
        var tenant = await CreateTenant();
        var id = await CreateAccount(tenant);
        var token = await Login(id, tenant);
        var pat = await PersonalToken(token);
        var external = await WechatSession(id, tenant);
        (await CurrentUser(external)).ShouldBe(id);
        var password = "OtherPass456!".ToMd5();
        using var actor = resetByAdmin ? SuperAdminClient : Client(token);
        if (resetByAdmin) actor.DefaultRequestHeaders.Add("__tenant", tenant);
        if (resetByAdmin)
        {
            var (result, _) = await actor.PostGqlRequest(
                "mutation($id: String!, $pwd: String!) { resetUserPassword(request: { userId: $id, password: $pwd }) { id } }",
                new { id, pwd = password });
            result["errors"].ShouldBeNull();
            result["data"]!["resetUserPassword"]!["id"]!.GetValue<string>().ShouldBe(id);
        }
        else
        {
            var (result, _) = await actor.PostGqlRequest(
                "mutation($old: String!, $pwd: String!) { changePassword(request: { originPassword: $old, newPassword: $pwd }) }",
                new { old = Password, pwd = password });
            result["errors"].ShouldBeNull();
            result["data"]!["changePassword"]!.GetValue<bool>().ShouldBeTrue();
        }
        foreach (var credential in new[] { token, pat, external }) (await CurrentUser(credential)).ShouldBeNull();
        using var scope = RootService.CreateScope();
        var read = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        read.Query<UserSession>().Any(x => x.UserId == id).ShouldBeFalse();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        read.Query<User>().Single(x => x.Id == id).CheckPassword(Password).ShouldBeFalse();
        (await CurrentUser(await Login(id, tenant, password))).ShouldBe(id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisabledAccountOrTenant_RejectsSessionsAndRequiresNewLogin(bool tenant)
    {
        var code = await CreateTenant();
        var id = await CreateAccount(code);
        var token = await Login(id, code);
        var pat = await PersonalToken(token);
        var external = await WechatSession(id, code);
        foreach (var credential in new[] { token, pat, external }) (await CurrentUser(credential)).ShouldBe(id);

        async Task SetEnabled(bool enabled)
        {
            using var scope = RootService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var current = tenant ? null : scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            if (tenant) await uow.Request(new SetTenantAvailabilityRequest(code, enabled, TenantImpact.Read(uow, code).Version));
            else await uow.Request(new EditUserRequest { Id = id, Revision = uow.Query<Geex.Extensions.Identity.IUser>().Single(x => x.Id == id).Revision, IsEnable = enabled });
            await uow.SaveChanges();
        }

        await SetEnabled(false);
        foreach (var credential in new[] { token, pat, external }) (await CurrentUser(credential)).ShouldBeNull();
        using (var scope = RootService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
            var error = await Should.ThrowAsync<BusinessException>(() =>
                uow.Request(new AuthenticateRequest { UserIdentifier = id, Password = Password }));
            error.ExceptionName.ShouldBe(GeexExceptionType.ValidationFailed.Name);
            await Should.ThrowAsync<BusinessException>(() => uow.Request(new ResolveLoginRequest
                { LoginProvider = WechatLoginProviders.WechatWeb, Code = FakeWechatApiClient.RegisterWeb(id) }));
        }
        await SetEnabled(true);
        foreach (var credential in new[] { token, pat, external }) (await CurrentUser(credential)).ShouldBeNull();
        (await CurrentUser(await Login(id, code))).ShouldBe(id);
    }

    [Fact]
    public async Task DirectEntityDeactivation_DoesNotRestorePreviousLoginWhenEnabled()
    {
        var id = await CreateAccount();
        var token = await Login(id);
        (await CurrentUser(token)).ShouldBe(id);
        foreach (var enabled in new[] { false, true })
        {
            using var scope = RootService.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.Query<User>().Single(x => x.Id == id).IsEnable = enabled;
            await uow.SaveChanges();
            (await CurrentUser(token)).ShouldBeNull();
        }
        (await CurrentUser(await Login(id))).ShouldBe(id);
    }

    [Fact]
    public async Task LinkToken_RequiresLocalIdentityAndOriginalTenant()
    {
        var code = await CreateTenant();
        var id = await CreateAccount(code);
        var token = await Login(id, code);
        var pat = await PersonalToken(token);
        var ticket = await LinkTicket(code);
        const string link = "mutation($token: String!) { linkLogin(request: { userLoginLinkToken: $token }) { token } }";
        using var denied = Client(pat);
        var (refused, _) = await denied.PostGqlRequest(link, new { token = ticket }, ignoreError: true);
        refused["errors"]?[0]?["extensions"]?["code"]?.GetValue<string>().ShouldBe("VALIDATION_ERROR");
        using (var scope = RootService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var error = await Should.ThrowAsync<BusinessException>(() => uow.Request(new RegisterAndLinkLoginRequest
                { UserLoginLinkToken = ticket, Username = $"out_{ObjectId.GenerateNewId()}", Password = Password }));
            error.ExceptionName.ShouldBe(GeexExceptionType.ValidationFailed.Name);
        }
        using var allowed = Client(token);
        var (success, _) = await allowed.PostGqlRequest(link, new { token = ticket });
        success["errors"].ShouldBeNull();
        (await CurrentUser(success["data"]!["linkLogin"]!["token"]!.GetValue<string>())).ShouldBe(id);
        var (rejected, _) = await allowed.PostGqlRequest(link, new { token = ticket }, ignoreError: true);
        rejected["errors"]?[0]?["extensions"]?["code"]?.GetValue<string>().ShouldBe("VALIDATION_ERROR");
    }

    [Fact]
    public async Task ConcurrentLinkRequests_ConsumeExactlyOneTicket()
    {
        var id = await CreateAccount();
        var token = await Login(id);
        var ticket = await LinkTicket();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Link()
        {
            using var client = Client(token);
            await start.Task;
            var (result, _) = await client.PostGqlRequest(
                "mutation($ticket: String!) { linkLogin(request: { userLoginLinkToken: $ticket }) { userId } }",
                new { ticket }, ignoreError: true);
            if (result["errors"] is { } errors)
            {
                errors[0]!["extensions"]!["code"]!.GetValue<string>().ShouldBe("VALIDATION_ERROR");
                errors[0]!["message"]!.GetValue<string>().ShouldContain("UserLoginLinkToken");
                return false;
            }
            result["data"]!["linkLogin"]!["userId"]!.GetValue<string>().ShouldBe(id);
            return true;
        }
        var tasks = Enumerable.Range(0, 5).Select(_ => Link()).ToArray();
        start.SetResult();
        (await Task.WhenAll(tasks)).Count(success => success).ShouldBe(1);
        using var scope = RootService.CreateScope();
        var read = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        read.Query<UserLogin>().Count(x => x.UserId == id && x.LoginProvider == WechatLoginProviders.WechatWeb).ShouldBe(1);
        read.Query<UserSession>().Count(x => x.UserId == id && x.LoginProvider == WechatLoginProviders.WechatWeb).ShouldBe(1);
    }

    private async Task<string> LinkTicket(string? tenant = null)
    {
        using var scope = RootService.CreateScope();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var result = await uow.Request(new ResolveLoginRequest
        {
            LoginProvider = WechatLoginProviders.WechatWeb,
            Code = FakeWechatApiClient.RegisterWeb(ObjectId.GenerateNewId().ToString())
        });
        return result.UserLoginLinkToken!;
    }

    private async Task<string> WechatSession(string id, string tenant)
    {
        using var scope = RootService.CreateScope();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = uow.Query<User>().Single(x => x.Id == id);
        user.UpsertLogin(WechatLoginProviders.WechatWeb, id);
        await uow.SaveChanges();
        var login = await uow.Request(new ResolveLoginRequest
            { LoginProvider = WechatLoginProviders.WechatWeb, Code = FakeWechatApiClient.RegisterWeb(id) });
        await uow.SaveChanges();
        return login.Session!.Token;
    }

    private async Task<string> CreateTenant()
    {
        using var scope = RootService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var code = $"session_{ObjectId.GenerateNewId()}";
        uow.Create(new CreateTenantRequest { Code = code, Name = code });
        await uow.SaveChanges();
        return code;
    }

    private async Task<string> CreateAccount(string? tenant = null, string? phone = null, bool enabled = true)
    {
        using var scope = RootService.CreateScope();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = uow.Create(new CreateUserRequest { Username = $"session_{ObjectId.GenerateNewId()}", Password = Password, PhoneNumber = phone, IsEnable = enabled });
        await uow.SaveChanges();
        return user.Id;
    }

    private async Task<string> Login(string id, string? tenant = null, string? password = null)
    {
        using var client = AnonymousClient;
        if (tenant != null) client.DefaultRequestHeaders.Add("__tenant", tenant);
        var (result, _) = await client.PostGqlRequest(
            "mutation($id: String!, $password: String!) { authenticate(request: { userIdentifier: $id, password: $password }) { token } }",
            new { id, password = password ?? Password });
        result["errors"].ShouldBeNull();
        return result["data"]!["authenticate"]!["token"]!.GetValue<string>();
    }

    private HttpClient Client(string token, string scheme = "Local")
    {
        var client = AnonymousClient;
        client.BaseAddress = new Uri("https://tests.api.geex.tech");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(scheme, token);
        return client;
    }

    private async Task<string?> CurrentUser(string token, string scheme = "Local")
    {
        using var client = Client(token, scheme);
        var (result, _) = await client.PostGqlRequest("query { currentUser { id } }", ignoreError: true);
        return result["data"]?["currentUser"]?["id"]?.GetValue<string>();
    }

    private async Task<string> PersonalToken(string token)
    {
        using var client = Client(token);
        var (result, _) = await client.PostGqlRequest("mutation { generatePersonalAccessToken(request: { expireInSeconds: 600 }) { token } }");
        result["errors"].ShouldBeNull();
        return result["data"]!["generatePersonalAccessToken"]!["token"]!.GetValue<string>();
    }
}
