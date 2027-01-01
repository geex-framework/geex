using System.Security.Claims;
using Geex.Extensions.MultiTenant.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Xunit;

namespace Geex.Tests.UnitTests;

public class CurrentTenantResolverTests
{
    [Theory]
    [InlineData("")]
    [InlineData("north")]
    public async Task Parallel_fields_share_the_selected_cookie(string selection)
    {
        var context = new DefaultHttpContext { User = Principal(GeexConstants.SuperAdminId, "") };
        context.Request.Headers.Cookie = "__tenant=" + selection;
        var cookies = new CountingCookies(context.Request.Cookies);
        context.Features.Set<IRequestCookiesFeature>(cookies);
        var resolver = new CurrentTenantResolver(new Accessor(context));

        var values = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(resolver.Resolve)));

        Assert.All(values, value => Assert.Equal(selection, value));
        Assert.Equal(1, cookies.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explicit_host_selection_takes_precedence_over_a_shared_tenant_cookie(bool query)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Cookie = "__tenant=south";
        if (query) context.Request.QueryString = new QueryString("?__tenant=");
        else context.Request.Headers["__tenant"] = "";
        var resolver = new CurrentTenantResolver(new Accessor(context));
        Assert.Equal("", resolver.Resolve());
        context.User = Principal(GeexConstants.SuperAdminId, "");
        Assert.Equal("", resolver.Resolve());
    }

    [Theory]
    [InlineData("north")]
    [InlineData("")]
    public void Authentication_binds_the_account_after_anonymous_tenant_selection(string accountTenant)
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString("?__tenant=query");
        context.Request.Headers["__tenant"] = "header";
        context.Request.Headers.Cookie = "__tenant=cookie";
        var resolver = new CurrentTenantResolver(new Accessor(context));

        Assert.Equal("query", resolver.Resolve());
        context.User = Principal("member", accountTenant);
        Assert.Equal(accountTenant, resolver.Resolve());
    }

    [Theory]
    [InlineData("member", "east", "east")]
    [InlineData("member", "", "")]
    [InlineData(GeexConstants.SuperAdminId, "", "west")]
    public async Task Parallel_fields_share_the_authenticated_tenant_without_reading_the_request_again(
        string user, string accountTenant, string expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers["__tenant"] = "west";
        var accessor = new Accessor(context);
        var resolver = new CurrentTenantResolver(accessor);
        Assert.Equal("west", resolver.Resolve());
        context.User = Principal(user, accountTenant);
        Assert.Equal(expected, resolver.Resolve());
        var reads = accessor.Reads;

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fields = Enumerable.Range(0, 8).Select(async _ =>
        {
            await start.Task;
            return resolver.Resolve();
        }).ToArray();
        start.SetResult();

        Assert.All(await Task.WhenAll(fields), value => Assert.Equal(expected, value));
        Assert.Equal(reads, accessor.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Empty_tenant_claim_uses_request_selection_only_for_legacy_host(bool legacy)
    {
        var context = new DefaultHttpContext { User = Principal("member", "") };
        context.Request.Headers["__tenant"] = "default";
        var resolver = new CurrentTenantResolver(new Accessor(context),
            legacy ? new LegacyIdentityBehaviorOptions { Enabled = true } : null);

        Assert.Equal(legacy ? "default" : "", resolver.Resolve());
    }

    [Fact]
    public void Legacy_explicit_tenant_claim_still_takes_precedence()
    {
        var context = new DefaultHttpContext { User = Principal("member", "north") };
        context.Request.Headers["__tenant"] = "west";
        var resolver = new CurrentTenantResolver(new Accessor(context), new LegacyIdentityBehaviorOptions { Enabled = true });

        Assert.Equal("north", resolver.Resolve());
    }

    private static ClaimsPrincipal Principal(string id, string tenant) =>
        new(new ClaimsIdentity([new Claim("sub", id), new Claim("__tenant", tenant)], "Test"));

    private sealed class Accessor(HttpContext context) : IHttpContextAccessor
    {
        private int _reads;
        public int Reads => _reads;
        public HttpContext? HttpContext
        {
            get
            {
                Interlocked.Increment(ref _reads);
                return field;
            }
            set;
        } = context;
    }

    private sealed class CountingCookies(IRequestCookieCollection cookies) : IRequestCookiesFeature
    {
        private int _reads;
        public int Reads => _reads;
        public IRequestCookieCollection Cookies
        {
            get
            {
                Interlocked.Increment(ref _reads);
                return cookies;
            }
            set => cookies = value;
        }
    }
}
