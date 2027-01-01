using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Geex.Gql.Types;
using HotChocolate;
using HotChocolate.Authorization;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public sealed class DefaultAccessMutation : MutationExtension<DefaultAccessMutation>
{
    public bool WriteAccessProbe(string id, [Service] IMemoryCache cache) => cache.Set(id, true);
}

[Collection(nameof(TestsCollection))]
public sealed class DefaultAccessTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Theory]
    [InlineData("currentUser { id }")]
    [InlineData("activeSettings { name value }")]
    [InlineData("myPermissions")]
    [InlineData("tenant(code: \"example\") { code }")]
    public async Task PublicFieldDoesNotMakeItsSiblingPublic(string selection)
    {
        using var client = AnonymousClient;
        using var response = await client.PostAsJsonAsync(GqlEndpoint, new
        {
            query = $"query {{ smsPasswordRecoveryAvailable ... on Query {{ protectedField: {selection} }} }}"
        });
        var (result, body) = await response.ParseGraphQLResponse(ignoreError: true);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, body);
        var error = result["errors"]!.AsArray().Single()!;
        error["path"]![0]!.GetValue<string>().ShouldBe("protectedField");
        error["extensions"]!["code"]!.GetValue<string>().ShouldBe("AUTH_NOT_AUTHORIZED");
        (result["data"]?["protectedField"]).ShouldBeNull();
    }

    [Fact]
    public async Task UnmarkedMutationRejectsBeforeResolverAndAcceptsAnAuthenticatedRequest()
    {
        var id = Guid.NewGuid().ToString();
        var request = new { query = "mutation($id: String!) { writeAccessProbe(id: $id) }", variables = new { id } };
        using var anonymous = AnonymousClient;
        using var denied = await anonymous.PostAsJsonAsync(GqlEndpoint, request);
        var cache = ScopedService.GetRequiredService<IMemoryCache>();
        cache.TryGetValue(id, out _).ShouldBeFalse();
        denied.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var authenticated = SuperAdminClient;
        using var allowed = await authenticated.PostAsJsonAsync(GqlEndpoint, request);
        var (result, _) = await allowed.ParseGraphQLResponse();
        result["data"]!["writeAccessProbe"]!.GetValue<bool>().ShouldBeTrue();
        cache.Get<bool>(id).ShouldBeTrue();
        cache.Remove(id);
    }

    [Fact]
    public async Task AnonymousSubscriptionIsRejectedBeforeOpeningAStream()
    {
        var executor = await ScopedService.GetRequiredService<IRequestExecutorBuilder>().BuildRequestExecutorAsync();
        await using var result = await executor.ExecuteAsync(QueryRequestBuilder.New()
            .SetQuery("subscription { onBatchLoadEntities { thisId } }")
            .SetUser(new ClaimsPrincipal(new ClaimsIdentity()))
            .SetServices(ScopedService)
            .Create());
        var error = result.ExpectQueryResult().Errors!.Single();
        error.Code.ShouldBe("AUTH_NOT_AUTHORIZED", error.Message);
    }

    [Theory]
    [InlineData(StatusCodes.Status401Unauthorized)]
    [InlineData(StatusCodes.Status403Forbidden)]
    public async Task HttpDenialWithoutAnAuthenticationSchemeReturnsAStatusCode(int expected)
    {
        await using var services = new ServiceCollection().AddLogging().AddAuthentication().Services.BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        var policy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        var result = expected == StatusCodes.Status401Unauthorized
            ? PolicyAuthorizationResult.Challenge()
            : PolicyAuthorizationResult.Forbid();
        var handler = ScopedService.GetRequiredService<IAuthorizationMiddlewareResultHandler>();

        await handler.HandleAsync(_ => throw new InvalidOperationException("Endpoint must not run."), context, policy, result);

        context.Response.StatusCode.ShouldBe(expected);
    }

    [Fact]
    public async Task AnonymousLoginOnlyDiscoversEnabledClientModulesForThisHost()
    {
        using var client = AnonymousClient;
        var (result, _) = await client.PostGqlRequest("{ enabledModules }");
        result["errors"].ShouldBeNull();
        var modules = result["data"]!["enabledModules"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray();
        modules.ShouldContain("multiTenant");
        modules.ShouldContain("approvalFlows");
        modules.ShouldContain("authentication");
        modules.ShouldNotContain("backups"); // present in DependsOn, disabled in appsettings.Test.json
        modules.ShouldNotContain("logging");
        modules.ShouldNotContain("test");
        modules.ShouldBe(modules.Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AnonymousClientCanStartRecoveryAndDiscoverTheIdentityProvider()
    {
        using var client = AnonymousClient;
        client.BaseAddress = new Uri("https://tests.api.geex.tech");
        var (result, _) = await client.PostGqlRequest("{ smsPasswordRecoveryAvailable }");
        result["errors"].ShouldBeNull();
        result["data"]!["smsPasswordRecoveryAvailable"]!.GetValue<bool>();
        using var health = await client.GetAsync("/health");
        health.StatusCode.ShouldBe(HttpStatusCode.OK);
        var configuration = await client.GetFromJsonAsync<JsonObject>("/.well-known/openid-configuration");
        configuration!["token_endpoint"]!.GetValue<string>().ShouldEndWith("/idsvr/token");
    }

    [Fact]
    public void SchemaProtectsEveryOperationTypeAndOnlyExemptsPublicFields()
    {
        var schema = ScopedService.GetRequiredService<ISchema>();
        var roots = new[] { schema.QueryType, schema.MutationType!, schema.SubscriptionType! };
        foreach (var root in roots)
        {
            root.Directives.Where(d => d.Type.Name == "authorize")
                .Select(d => d.AsValue<AuthorizeDirective>().Policy).ShouldContain((string?)null);
        }

        var tenantCheck = schema.MutationType!.Fields["checkTenant"].Type.NamedType().ShouldBeAssignableTo<ObjectType>();
        tenantCheck.Fields.Where(f => !f.IsIntrospectionField).Select(f => f.Name)
            .Order().ShouldBe(new[] { "code", "isEnabled", "name" });

        var anonymous = roots.SelectMany(root => root.Fields
            .Where(field => field.ContextData.ContainsKey(WellKnownContextData.AllowAnonymous))
            .Select(field => $"{root.Name}.{field.Name}"));
        anonymous.Order().ShouldBe(new[]
        {
            "Mutation.authenticate", "Mutation.checkTenant", "Mutation.federateAuthenticate",
            "Mutation.generateCaptcha", "Mutation.register", "Mutation.registerAndLinkLogin",
            "Mutation.resetPasswordBySms", "Mutation.resolveLogin", "Query.orgsCache", "Query.rolesCache", "Query.usersCache", "Query.passwordLoginCaptchaRequired",
            "Query.smsPasswordRecoveryAvailable", "Query.enabledModules"
        }.Order());
    }
}
