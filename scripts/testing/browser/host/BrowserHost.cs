using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Geex;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using StackExchange.Redis;

internal static class BrowserHost
{
    public static async Task Main(string[] args)
    {
        var port = ushort.Parse(args[0]);
        var origin = $"https://127.0.0.1:{port}";
        var mongo = ushort.Parse(args[1]);
        var redis = ushort.Parse(args[2]);
        var run = "geex_browser_" + Guid.NewGuid().ToString("N");
        var output = Path.GetFullPath(args[3]);
        var redisDb = byte.Parse(args[4]);
        using (var cache = await ConnectionMultiplexer.ConnectAsync($"127.0.0.1:{redis}"))
        {
            if (await cache.GetServer("127.0.0.1", redis).DatabaseSizeAsync(redisDb) != 0)
                throw new InvalidOperationException("Use an empty database on a dedicated test Redis instance.");
        }
        var password = Environment.GetEnvironmentVariable("GEEX_BROWSER_PASSWORD")
            ?? throw new InvalidOperationException("Missing test password.");

        // Start with new test data. Never invoke the suite's database/Redis cleanup against an existing host.
        Environment.SetEnvironmentVariable("GeexCoreModuleOptions__Host", origin);
        Environment.SetEnvironmentVariable("GeexCoreModuleOptions__ConnectionString",
            $"mongodb://127.0.0.1:{mongo}/{run}?replicaSet=rs0");
        Environment.SetEnvironmentVariable("GeexCoreModuleOptions__Redis__Hosts__0__Host", "127.0.0.1");
        Environment.SetEnvironmentVariable("GeexCoreModuleOptions__Redis__Hosts__0__Port", redis.ToString());
        Environment.SetEnvironmentVariable("GeexCoreModuleOptions__Redis__Database", redisDb.ToString());
        Environment.SetEnvironmentVariable("GeexCoreModuleOptions__Redis__Password", "");
        Environment.SetEnvironmentVariable("BlobStorageModuleOptions__FileSystemStoragePath", Path.Combine(output, run, "files"));
        Environment.SetEnvironmentVariable("BlobStorageModuleOptions__CacheStoragePath", Path.Combine(output, run, "cache"));
        Environment.SetEnvironmentVariable("BackgroundJobModuleOptions__Disabled", "true");

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Schannel cannot use the ephemeral RSA handle returned by CreateSelfSigned.
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null);

        using var host = Geex.Tests.Program.CreateHostBuilder()
            .UseContentRoot(AppContext.BaseDirectory)
            .ConfigureWebHost(web => web
                .UseKestrel(options => options.Listen(IPAddress.Loopback, port, socket => socket.UseHttps(certificate)))
                .ConfigureServices(services => services.AddSingleton<IStartupFilter>(new Pages(output))))
            .ConfigureLogging(logs => logs.SetMinimumLevel(LogLevel.Warning))
            .Build();
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var login = new Uri(origin + "/authentication/login");
            await clients.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = "geex_browser", RedirectUris = { login }, PostLogoutRedirectUris = { login }
            });
            await Seed(host.Services, password.ToMd5());
            Console.WriteLine($"READY {run}");
            await Console.In.ReadLineAsync();
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static async Task Seed(IServiceProvider services, string password)
    {
        using (var scope = services.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Create(new CreateTenantRequest { Code = "east", Name = "东仓" });
            work.Create(new CreateTenantRequest { Code = "closed", Name = "已关闭仓库" }).IsEnabled = false;
            await work.SaveChanges();
        }

        await Inbox(null, "reader", "仓库盘点通知");
        await Inbox("east", "reader", "东仓到货通知");
        await Inbox(null, "temporary", "交接班安排");
        await Inbox(null, "packer", "装箱复核", "退货待办");
        await Inbox(null, "driver", "派车单");
        await Inbox(null, "clerk", Enumerable.Range(1, 51).Select(n => $"发货单-{n:D3}").ToArray());
        await Inbox(null, "dispatcher");
        await Inbox(null, "inspector", "保留的验收通知");
        await Inbox(null, "stockkeeper", "仓库盘点通知");
        await Inbox(null, "shipper");
        await Inbox(null, "receiver", "入库清单");
        await Inbox(null, "publisher");
        await Inbox(null, "scheduler");
        await Inbox(null, "dockworker");
        await Inbox(null, "coordinator");
        await Inbox(null, "editor");
        await Inbox(null, "buyer");
        await Inbox(null, "auditor");
        await Inbox(null, "courier", "配送路线调整");
        await Inbox(null, "applicant");
        await Inbox(null, "requestclerk");
        await Inbox(null, "warehouselead");
        await Inbox(null, "receivingagent");
        await Inbox(null, "qualitylead");
        await Inbox(null, "foreman");
        await Inbox(null, "controller");
        await Inbox(null, "requester");
        await Inbox(null, "supervisor");
        await Inbox(null, "quality");
        await Inbox(null, "finance");
        await Inbox(null, "north", "北站交接");
        await Inbox(null, "south", "南站交接");
        await Inbox(null, "reviewer", Enumerable.Range(1, 51).Select(n => $"待验单-{n:D3}").ToArray());

        async Task Inbox(string? tenant, string name, params string[] titles)
        {
            using var scope = services.CreateScope();
            using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var user = work.Create(new CreateUserRequest { Username = name, Password = password });
            foreach (var title in titles)
                await work.Attach(new Message(title, MessageSeverityType.Info)).DistributeAsync(user.Id);
            await work.SaveChanges();
        }
    }

    private sealed class Pages(string output) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, resume) =>
            {
                // The application normally generates these enum exports from its own GraphQL schema.
                if (context.Request.Path == "/enums.js" && HttpMethods.IsGet(context.Request.Method))
                {
                    var resolver = context.RequestServices.GetRequiredService<IRequestExecutorResolver>();
                    var schema = (await resolver.GetRequestExecutorAsync()).Schema;
                    var enums = schema.Types.OfType<EnumType>().Where(type => !type.Name.StartsWith("__"))
                        .Select(type => $"export const {type.Name} = {JsonSerializer.Serialize(type.Values.ToDictionary(x => x.Name, x => x.Name))};");
                    context.Response.ContentType = "text/javascript";
                    await context.Response.WriteAsync(string.Join("\n", enums));
                    return;
                }
                var file = context.Request.Path.Value switch
                {
                    "/" or "/authentication/login" or "/identity/me" or "/messaging/unread" or "/messaging/admin" => "index.html",
                    _ when context.Request.Path.StartsWithSegments("/approval-flows") => "index.html",
                    "/app.js" => "app.js",
                    "/app.css" => "app.css",
                    _ => null
                };
                if (file is null || !HttpMethods.IsGet(context.Request.Method))
                {
                    await resume();
                    return;
                }
                context.Response.ContentType = file switch
                {
                    "app.js" => "text/javascript",
                    "app.css" => "text/css",
                    _ => "text/html; charset=utf-8"
                };
                await context.Response.SendFileAsync(Path.Combine(output, file));
            });
            next(app);
        };
    }
}
