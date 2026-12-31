using System.Net;
using System.Security.Claims;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.BlobStorage.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Geex.Extensions.Backups.Tests;

internal sealed class DownloadServer(WebApplication app, HttpClient client) : IAsyncDisposable
{
    public HttpClient Client { get; } = client;
    public string Ticket(string id, DateTimeOffset expiry) => CacheDownloadTicket.Issue(app.Services, id, expiry);

    public static async Task<DownloadServer> Start(Func<string, IBlobObject?> findBlob, bool signIn = true)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer().AddCookie();
        var app = builder.Build();
        app.UseAuthentication();
        app.MapPost("/test-session/{name}", (string name, HttpContext context) => context.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)],
                CookieAuthenticationDefaults.AuthenticationScheme))));
        app.Map("/download", context => MicrosoftAspNetCoreBuilderExtension.DownloadAsync(context, findBlob));
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
        if (signIn)
        {
            using var login = await client.PostAsync("/test-session/reader", null);
            login.EnsureSuccessStatusCode();
        }
        return new DownloadServer(app, client);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
