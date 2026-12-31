using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Geex;
using Geex.Common;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.Authentication.Wechat;
using Geex.Extensions.Authentication.Wechat.Core;
using Geex.Extensions.Backups;
using Geex.Extensions.Captcha;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Core.Sms;
using Geex.Extensions.Mocking;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.MultiTenant;
using Geex.Tests.FeatureTests;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using StackExchange.Redis;
using Volo.Abp.Modularity;

// Payments depends on MultiTenant. The same browser bundle must also work with neither installed.
[DependsOn(typeof(GeexCommonModule), typeof(ApprovalFlowModule), typeof(BackupsModule),
    typeof(MockingModule), typeof(CaptchaModule), typeof(AuthenticationWechatModule))]
public sealed class SingleTenantModule : GeexEntryModule<SingleTenantModule>
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        context.Services.RemoveAll<IWechatApiClient>();
        context.Services.AddSingleton<IWechatApiClient, FakeWechatApiClient>();
        base.ConfigureServices(context);
    }
}

internal static class BrowserHost
{
    private const string RecoveryPhone = "13900007166";

    public static async Task Main(string[] args)
    {
        var port = ushort.Parse(args[0]);
        var origin = $"https://127.0.0.1:{port}";
        var mongo = ushort.Parse(args[1]);
        var redis = ushort.Parse(args[2]);
        var singleTenant = args.Length == 6 && args[5] == "--single-tenant";
        var peer = args.Length == 6 && !singleTenant;
        const string prefix = "geex_browser_";
        var run = peer ? args[5] : prefix + Guid.NewGuid().ToString("N");
        var output = Path.GetFullPath(args[3]);
        var redisDb = byte.Parse(args[4]);
        using (var cache = await ConnectionMultiplexer.ConnectAsync($"127.0.0.1:{redis}"))
        {
            var marker = $"browser-host:{run}";
            var db = cache.GetDatabase(redisDb);
            if (peer)
            {
                if (!run.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(run[prefix.Length..], "N", out _)
                    || await db.StringGetAsync(marker) != mongo.ToString())
                    throw new InvalidOperationException("Only join the primary browser host's dedicated services.");
            }
            else
            {
                if (await cache.GetServer("127.0.0.1", redis).DatabaseSizeAsync(redisDb) != 0)
                    throw new InvalidOperationException("Use an empty database on a dedicated test Redis instance.");
                await db.StringSetAsync(marker, mongo.ToString());
            }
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
        Environment.SetEnvironmentVariable("BackupsModuleOptions__Enabled", "true");
        Environment.SetEnvironmentVariable("BackupsModuleOptions__AutomaticEnabled", "false");
        Environment.SetEnvironmentVariable("BackupsModuleOptions__WorkingDirectory", Path.Combine(output, run, "backup"));
        Environment.SetEnvironmentVariable("BackgroundJobModuleOptions__Disabled", "true");
        Environment.SetEnvironmentVariable("MessagingModuleOptions__UseVirtualSms", singleTenant ? "false" : "true");

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Schannel cannot use the ephemeral RSA handle returned by CreateSelfSigned.
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null);

        var builder = singleTenant ? Geex.Tests.Program.CreateModuleHost<SingleTenantModule>() : Geex.Tests.Program.CreateHostBuilder();
        using var host = builder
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
            var schema = (await scope.ServiceProvider.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync()).Schema;
            Directory.CreateDirectory(Path.Combine(output, run));
            await File.WriteAllTextAsync(Path.Combine(output, run, "schema.graphql"), schema.ToString());
            var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var descriptor = new OpenIddictApplicationDescriptor { ClientId = "geex_browser" };
            var existing = await clients.FindByClientIdAsync(descriptor.ClientId);
            if (existing != null) await clients.PopulateAsync(descriptor, existing);
            foreach (var path in new[] { "/authentication/login", "/auth/login" })
            {
                var login = new Uri(origin + path);
                descriptor.RedirectUris.Add(login);
                descriptor.PostLogoutRedirectUris.Add(login);
            }
            if (existing == null) await clients.CreateAsync(descriptor);
            else await clients.UpdateAsync(existing, descriptor);
            if (!peer) await Seed(host.Services, password.ToMd5(), singleTenant);
            var accounts = MongoDB.Entities.DB.Collection<User>().CollectionNamespace.CollectionName;
            Console.WriteLine($"READY {run} {accounts}");
            // The parent test can read this fixture's virtual inbox without exposing a web endpoint.
            while (await Console.In.ReadLineAsync() is "READ_RECOVERY_SMS")
            {
                var codes = VirtualSmsStore.Sent.Where(s => s.Phone == RecoveryPhone).SelectMany(s => s.Params).ToArray();
                Console.WriteLine("RECOVERY_SMS " + (codes.Length == 1 ? codes[0] : "unavailable"));
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static async Task Seed(IServiceProvider services, string password, bool singleTenant)
    {
        if (singleTenant)
        {
            FakeWechatApiClient.WebCodes["scan-host-link"] = new()
            {
                OpenId = "host-reader", AccessToken = "test-host-link", ErrCode = "0"
            };
            await Management.SeedHostRole(services, password);
            await Inbox(null, "reader", "仓库盘点通知");
            return;
        }
        using (var scope = services.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Create(new CreateTenantRequest { Code = "east", Name = "东仓" });
            work.Create(new CreateTenantRequest { Code = "dispatch", Name = "调度中心" });
            work.Create(new CreateTenantRequest { Code = "closed", Name = "已关闭仓库" }).IsEnabled = false;
            await work.SaveChanges();
        }

        await Management.Seed(services, password);
        await Inbox(null, "reader", "仓库盘点通知");
        await Inbox(null, "wechatreader", "微信收货回执");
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
        await Inbox(null, "handoverowner");
        await Inbox(null, "handoverclerk");
        await Inbox(null, "shiftowner");
        await Inbox(null, "firstchecker");
        await Inbox(null, "secondchecker");
        await Inbox(null, "reliefchecker");
        await Inbox(null, "foreman");
        await Inbox(null, "controller");
        await Inbox(null, "requester");
        await Inbox(null, "supervisor");
        await Inbox(null, "quality");
        await Inbox(null, "finance");
        await Inbox(null, "north", "北站交接");
        await Inbox(null, "south", "南站交接");
        await Inbox(null, "reviewer", Enumerable.Range(1, 51).Select(n => $"待验单-{n:D3}").ToArray());

        await Mailbox(null, new CreateUserRequest { Username = "routelead", Password = password, PhoneNumber = RecoveryPhone }, ["宿主路线"]);
        await Mailbox("east", new CreateUserRequest { Username = "routelead", Password = password, PhoneNumber = RecoveryPhone }, ["东仓派车"]);

        Task Inbox(string? tenant, string name, params string[] titles) =>
            Mailbox(tenant, new CreateUserRequest { Username = name, Password = password }, titles);

        async Task Mailbox(string? tenant, CreateUserRequest account, string[] titles)
        {
            using var scope = services.CreateScope();
            using var current = singleTenant ? null : scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var user = work.Create(account);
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
                    "/" or "/auth/login" or "/authentication/login" or "/authentication/forgot-password" or "/authentication/user-login-link" or "/identity/me" or "/identity/user" or "/identity/org" or "/multi-tenant" or "/payments" or "/backups" or "/messaging/unread" or "/messaging/admin" => "index.html",
                    _ when context.Request.Path.StartsWithSegments("/identity/user/edit") => "index.html",
                    _ when context.Request.Path.StartsWithSegments("/identity/role") => "index.html",
                    "/authentication/register" => "index.html",
                    _ when context.Request.Path.StartsWithSegments("/exception") => "index.html",
                    _ when context.Request.Path.StartsWithSegments("/settings") => "index.html",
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
