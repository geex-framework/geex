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

    private static ClaimsPrincipal Principal(string id, string tenant) =>
        new(new ClaimsIdentity([new Claim("sub", id), new Claim("__tenant", tenant)], "Test"));

    private sealed class Accessor(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = context;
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
