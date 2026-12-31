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
using Geex.Extensions.Payments;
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
var withPayments = bool.Parse(args[6]);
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
    var checkPayment = stage == "load" && withPayments;
    if (stage == "catalog" || checkPayment)
    {
        using var anonymous = host.GetTestClient();
        var capabilities = await Execute(anonymous, "mockingCapabilities",
            "query mockingCapabilities { mockingCapabilities { enabled payments sms } }", new { });
        if (stage == "catalog") await Record("channels.json", capabilities);
        if (!capabilities["enabled"]!.GetValue<bool>() || !capabilities["sms"]!.GetValue<bool>() ||
            capabilities["payments"]!.GetValue<bool>() != withPayments)
            throw new InvalidOperationException("The channels do not match the installed dispatch desk.");
        if (stage == "catalog") return;
    }

    using var client = await EmployeeClient("dispatcher", stage == "issue"
        ? [AppPermission.FromValue("dispatch_query_waybill"), AppPermission.FromValue("dispatch_mutation_createWaybill"),
            AppPermission.FromValue("dispatch_mutation_editWaybill")]
        : null);
    var query = await File.ReadAllTextAsync(args[5]);
    Task<JsonNode> Send(string operationName, object variables, HttpStatusCode expected = HttpStatusCode.OK)
        => Execute(client, operationName, query, variables, expected);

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
    if (checkPayment) await VerifyMockPayment();
}
finally
{
    await host.StopAsync();
}

async Task<HttpClient> EmployeeClient(string employee, List<AppPermission>? grants)
{
    using var scope = host.Services.CreateScope();
    var services = scope.ServiceProvider;
    var work = services.GetRequiredService<IUnitOfWork>();
    if (grants != null)
    {
        var account = work.Create(new CreateUserRequest { Username = employee, Password = Guid.NewGuid().ToString("N").ToMd5() });
        await work.SaveChanges();
        await work.Request(new AuthorizeRequest
        {
            Target = account.Id, AuthorizeTargetType = AuthorizeTargetType.User,
            PermissionRevision = work.GetEnforcer().ReadUserGrants(account.Id).Revision,
            AllowedPermissions = grants
        });
        await work.SaveChanges();
    }
    var user = work.Query<IUser>().Single(x => x.Username == employee);
    var token = services.GetRequiredService<GeexJwtSecurityTokenHandler>().CreateEncodedJwt(
        new GeexSecurityTokenDescriptor(user.Id, LoginProviderEnum.Local, services.GetRequiredService<UserTokenGenerateOptions>()));
    await user.BeginSessionAsync(LoginProviderEnum.Local, token);
    await work.SaveChanges();
    var client = host.GetTestClient();
    client.DefaultRequestHeaders.Add("Authorization", $"Local {token}");
    return client;
}

static async Task<JsonNode> Execute(HttpClient client, string operationName, string query, object variables,
    HttpStatusCode expected = HttpStatusCode.OK)
{
    using var response = await client.PostAsJsonAsync("/graphql", new { query, operationName, variables });
    var result = await response.Content.ReadFromJsonAsync<JsonNode>();
    // A checkout response can contain a live ticket even when GraphQL reports an error.
    if (response.StatusCode != expected || (expected == HttpStatusCode.OK && result?["errors"] != null))
        throw new InvalidOperationException($"{operationName} failed (HTTP {(int)response.StatusCode}).");
    if (expected != HttpStatusCode.OK) return JsonValue.Create((int)response.StatusCode)!;
    return result?["data"]?[operationName] ?? throw new InvalidOperationException($"{operationName} returned no data.");
}

async Task VerifyMockPayment()
{
    const decimal amount = 12.34m;
    using var cashier = await EmployeeClient("cashier", [PaymentsPermission.ProcessPayments, PaymentsPermission.Query]);
    var created = await Execute(cashier, "createPayment", """
        mutation createPayment($request: CreatePaymentRequest!) {
          createPayment(request: $request) { payment { clientSn status amount provider channel } prepay { codeUrl } }
        }
        """, new { request = new { requestNo = Guid.NewGuid().ToString("N"), amount,
            provider = "Virtual", channel = "Precreate", subject = "模拟收银" } });
    var payment = created["payment"] ?? throw new InvalidOperationException("Prepayment returned no payment.");
    var sn = (string?)payment["clientSn"];
    var provider = (string?)payment["provider"];
    var channel = (string?)payment["channel"];
    var prepay = new { status = (string?)payment["status"], amount = (decimal?)payment["amount"] };
    if (string.IsNullOrWhiteSpace(sn) || provider != "Virtual" || channel != "Precreate" ||
        prepay.status != "Paying" || prepay.amount != amount)
        throw new InvalidOperationException("Expected a numbered virtual prepayment for 12.34 in Paying status.");
    if (!Uri.TryCreate((string?)created["prepay"]?["codeUrl"], UriKind.Absolute, out var checkout) ||
        checkout.GetLeftPart(UriPartial.Authority) != cashier.BaseAddress!.GetLeftPart(UriPartial.Authority) ||
        checkout.Segments is not ["/", "mocking/", "payments/", var token])
        throw new InvalidOperationException("Expected a checkout ticket from this mock host.");

    using var visitor = host.GetTestClient();
    Task<JsonNode> Receipt() => Execute(visitor, "mockPaymentTransaction", """
        query mockPaymentTransaction($token: String!) {
          mockPaymentTransaction(token: $token) { clientSn status amount transactionId }
        }
        """, new { token });
    var checkoutBefore = Check(await Receipt(), "checkout before confirmation", "Paying");
    var confirmed = await Execute(visitor, "confirmMockPaymentTransaction", """
        mutation confirmMockPaymentTransaction($request: ConfirmMockPaymentTransactionRequest!) {
          confirmMockPaymentTransaction(request: $request) { status }
        }
        """, new { request = new { token, status = "Succeeded" } });
    if ((string?)confirmed["status"] != "Succeeded")
        throw new InvalidOperationException("The local checkout did not confirm the payment.");
    var settled = await Receipt();
    var checkoutAfter = Check(settled, "checkout after confirmation", "Succeeded");
    var transaction = (string?)settled["transactionId"];
    if (string.IsNullOrWhiteSpace(transaction))
        throw new InvalidOperationException("The confirmed checkout has no transaction reference.");

    Task<JsonNode> ReadPayment() => Execute(cashier, "payment", """
        query payment($sn: String!) {
          payment(clientSn: $sn) { clientSn status amount transactionId remainingRefundableAmount }
        }
        """, new { sn });
    var beforeSync = Check(await ReadPayment(), "payment before sync", "Paying");
    var sync = await Execute(cashier, "syncPayment", """
        mutation syncPayment($sn: String!) {
          syncPayment(request: {clientSn: $sn}) { clientSn status amount transactionId }
        }
        """, new { sn });
    var synced = Check(sync, "sync result", "Succeeded");
    var saved = await ReadPayment();
    var afterSync = Check(saved, "payment after sync", "Succeeded");
    var sameTransactionAtSync = (string?)sync["transactionId"] == transaction;
    var sameTransactionAfterSync = (string?)saved["transactionId"] == transaction;
    var remainingRefundableAmount = (decimal?)saved["remainingRefundableAmount"];
    if (!sameTransactionAtSync || !sameTransactionAfterSync || remainingRefundableAmount != amount)
        throw new InvalidOperationException("The synced transaction or refundable amount differs from the checkout.");
    await Record("payment.json", new { provider, channel, prepay, checkoutBefore, checkoutAfter,
        beforeSync, synced, afterSync, sameTransactionAtSync, sameTransactionAfterSync, remainingRefundableAmount });

    object Check(JsonNode row, string step, string expectedStatus)
    {
        var sameClientSn = (string?)row["clientSn"] == sn;
        var status = (string?)row["status"];
        var actualAmount = (decimal?)row["amount"];
        if (!sameClientSn || status != expectedStatus || actualAmount != amount)
            throw new InvalidOperationException($"Unexpected payment number, status or amount at {step}.");
        return new { status, amount = actualAmount, sameClientSn };
    }
}
