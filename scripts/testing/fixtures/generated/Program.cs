using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Autofac.Extensions.DependencyInjection;
using Geex;
using Geex.Common;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Utils;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Extensions.Identity;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using HotChocolate.Execution;
using Microsoft.AspNetCore.TestHost;
using Volo.Abp.DependencyInjection;

// The development host prints a temporary administrator credential during startup.
var report = Console.Out;
Console.SetOut(TextWriter.Null);
var stage = args[0];
var output = Path.GetFullPath(args[1]);
async Task Record(string name, object receipt)
{
    var json = JsonSerializer.Serialize(receipt);
    await File.WriteAllTextAsync(Path.Combine(output, name), json);
    await report.WriteLineAsync(json);
}

var mongo = ushort.Parse(args[2]);
var redis = ushort.Parse(args[3]);
var database = "geex_dispatch_" + Guid.ParseExact(args[4], "N").ToString("N");
using var host = Host.CreateDefaultBuilder()
    .UseEnvironment("Test")
    .UseContentRoot(AppContext.BaseDirectory)
    .UseServiceProviderFactory(new AutofacServiceProviderFactory())
    .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["GeexCoreModuleOptions:ConnectionString"] = $"mongodb://127.0.0.1:{mongo}/{database}?replicaSet=rs0",
        ["GeexCoreModuleOptions:Redis:Hosts:0:Host"] = "127.0.0.1",
        ["GeexCoreModuleOptions:Redis:Hosts:0:Port"] = redis.ToString(),
        ["GeexCoreModuleOptions:Redis:Database"] = "5",
        ["GeexCoreModuleOptions:Redis:Password"] = "",
        ["BlobStorageModuleOptions:FileSystemStoragePath"] = Path.Combine(output, "files"),
        ["BlobStorageModuleOptions:CacheStoragePath"] = Path.Combine(output, "cache"),
        ["BackgroundJobModuleOptions:Disabled"] = "true",
        ["MockingModuleOptions:Enabled"] = "true",
    }))
    .ConfigureWebHostDefaults(web =>
    {
        web.UseTestServer();
        web.ConfigureServices(services => services.AddApplication<CoreModule>());
        web.Configure(app => app.InitializeApplicationAsync().GetAwaiter().GetResult());
    })
    .Build();
await host.StartAsync();
try
{
    var executor = await host.Services.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
    await File.WriteAllTextAsync(Path.Combine(output, stage + ".graphql"), executor.Schema.ToString());
    if (stage == "catalog")
    {
        using var anonymous = host.GetTestClient();
        using var response = await anonymous.PostAsJsonAsync("/graphql", new
        {
            query = "query { mockingCapabilities { enabled payments sms } }"
        });
        response.EnsureSuccessStatusCode();
        var capabilities = (await response.Content.ReadFromJsonAsync<JsonNode>())!["data"]!["mockingCapabilities"]!;
        await Record("channels.json", capabilities);
        if (!capabilities["enabled"]!.GetValue<bool>() || !capabilities["sms"]!.GetValue<bool>() ||
            capabilities["payments"]!.GetValue<bool>() != bool.Parse(args[6]))
            throw new InvalidOperationException("The channels do not match the installed dispatch desk.");
        return;
    }

    using var scope = host.Services.CreateScope();
    var services = scope.ServiceProvider;
    var work = services.GetRequiredService<IUnitOfWork>();
    const string employee = "dispatcher";
    if (stage == "issue")
    {
        var account = work.Create(new CreateUserRequest { Username = employee, Password = Guid.NewGuid().ToString("N").ToMd5() });
        await work.SaveChanges();
        await work.Request(new AuthorizeRequest
        {
            Target = account.Id, AuthorizeTargetType = AuthorizeTargetType.User,
            PermissionRevision = work.GetEnforcer().ReadUserGrants(account.Id).Revision,
            AllowedPermissions = [AppPermission.FromValue("dispatch_query_waybill"),
                AppPermission.FromValue("dispatch_mutation_createWaybill"), AppPermission.FromValue("dispatch_mutation_editWaybill")]
        });
        await work.SaveChanges();
    }
    var user = work.Query<IUser>().Single(x => x.Username == employee);
    var token = services.GetRequiredService<GeexJwtSecurityTokenHandler>().CreateEncodedJwt(
        new GeexSecurityTokenDescriptor(user.Id, LoginProviderEnum.Local, services.GetRequiredService<UserTokenGenerateOptions>()));
    await user.BeginSessionAsync(LoginProviderEnum.Local, token);
    await work.SaveChanges();
    using var client = host.GetTestClient();
    client.DefaultRequestHeaders.Add("Authorization", $"Local {token}");

    var query = await File.ReadAllTextAsync(args[5]);
    async Task<JsonNode> Send(string operationName, object variables, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.PostAsJsonAsync("/graphql", new { query, operationName, variables });
        var body = await response.Content.ReadAsStringAsync();
        var result = JsonNode.Parse(body);
        if (response.StatusCode != expected || (expected == HttpStatusCode.OK && result?["errors"] != null))
            throw new InvalidOperationException($"{operationName}: {response.StatusCode} {body}");
        return expected == HttpStatusCode.OK ? result!["data"]![operationName]! : JsonValue.Create((int)response.StatusCode)!;
    }

    const string trackingNo = "SF-305";
    if (stage == "issue")
    {
        var issued = await Send("createWaybill", new { request = new { trackingNo, destination = "North" } });
        var saved = await Send("waybillById", new { id = issued["id"]!.GetValue<string>() });
        if (saved["trackingNo"]?.ToString() != trackingNo || saved["destination"]?.ToString() != "North")
            throw new InvalidOperationException("The dispatch desk could not reload the original waybill.");
        await Record("issued.json", saved);
        return;
    }
    var original = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(output, "issued.json")))!;
    var id = original["id"]!.GetValue<string>();
    var before = await Send("waybillById", new { id });
    if (before["id"]?.ToString() != id || !before.AsObject().ContainsKey("dock") || before["dock"] != null ||
        before["destination"]?.ToString() != "North" || before["trackingNo"]?.ToString() != trackingNo)
        throw new InvalidOperationException("Appending a dock changed an existing shipment.");

    var revision = before["revision"]!.GetValue<string>();
    await Send("editWaybill", new { request = new { id, revision, destination = "South", dock = "B7" } });
    var staleEditStatus = await Send("editWaybill", new { request = new { id, revision, destination = "North", dock = "A1" } },
        HttpStatusCode.Conflict);
    var found = await Send("waybill", new { request = new { dock = "B7" }, skip = 0, take = 10 });
    var match = found["items"]!.AsArray().Single()!;
    var label = await Send("pickupLabel", new { id });
    if (match["id"]?.ToString() != id || match["trackingNo"]?.ToString() != trackingNo ||
        match["dock"]?.ToString() != "B7" || match["destination"]?.ToString() != "South" ||
        label["address"]?.ToString() != "South")
        throw new InvalidOperationException("The loading list and pickup label disagree after a stale edit.");
    await Record("dispatch.json", new { before, staleEditStatus, match, label });
}
finally
{
    await host.StopAsync();
}
