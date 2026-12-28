using System.Diagnostics;
using System.Text.Json;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Geex.Extensions.Payments.Requests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;

namespace Geex.Upgrade.Tests;

internal enum Probe { OpenShift, ResumeShift, Reconcile }
internal sealed record Receipt(string? Rejection = null, Ledger? Payment = null, Shift? Shift = null);
internal sealed record Shift(string UserId, string? Nickname, string RoleId, string RoleName,
    string MessageId, string Title, MessageReceipt Delivery);
internal sealed record Ledger(string Id, string RequestNo, string ClientSn, string? TradeNo, decimal Amount,
    decimal Refunded, decimal Reserved, decimal Remaining, string? OpenRefund, decimal? OpenAmount);

internal sealed class UpgradeHost(Guid run, byte redisDatabase)
{
    private static string Setting(string suffix) => Environment.GetEnvironmentVariable("GEEX_UPGRADE_TEST_" + suffix)
        ?? throw new InvalidOperationException("Use scripts/testing/test-server.ps1 -Suite Upgrade.");

    private string Name => $"geex_upgrade_{run:N}";
    private string Mongo => $"mongodb://127.0.0.1:{ushort.Parse(Setting("MONGO_PORT"))}/{Name}?replicaSet=rs0";
    private string Output => Path.Combine(Path.GetFullPath(Setting("EVIDENCE")), Name);
    public IMongoDatabase Database => new MongoClient(Mongo).GetDatabase(Name);

    // The host registers process-wide BSON mappings. Restart the application without resetting its data.
    public async Task<Receipt> StartAsync(Probe probe)
    {
        Directory.CreateDirectory(Output);
        var attempt = Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(UpgradeHost).Assembly.Location, probe.ToString(), run.ToString("N"), redisDatabase.ToString(), attempt },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
            Environment = { ["DOTNET_ENVIRONMENT"] = "Test" },
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start upgrade host.");
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Upgrade host exited with {process.ExitCode}. {await errors}");
            return JsonSerializer.Deserialize<Receipt>(await File.ReadAllTextAsync(Path.Combine(Output, attempt + ".json")))!;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    public static async Task Main(string[] args)
    {
        if (args is not [var action, var name, var number, var attempt] || !Guid.TryParseExact(name, "N", out var id)
            || !Enum.TryParse<Probe>(action, out var probe) || !Enum.IsDefined(probe)
            || !byte.TryParse(number, out var db) || db is < 1 or > 15 || !Guid.TryParseExact(attempt, "N", out _))
            throw new ArgumentException("Only start a test process for an isolated upgrade database.");
        // Startup prints a temporary administrator credential. Only keep the business receipt and errors.
        Console.SetOut(TextWriter.Null);
        var run = new UpgradeHost(id, db);
        var receipt = await run.OpenAsync(probe);
        await File.WriteAllTextAsync(Path.Combine(run.Output, attempt + ".json"), JsonSerializer.Serialize(receipt));
    }

    private async Task<Receipt> OpenAsync(Probe probe)
    {
        var options = new Dictionary<string, string?>
        {
            ["GeexCoreModuleOptions:ConnectionString"] = Mongo,
            ["GeexCoreModuleOptions:AutoMigration"] = "true",
            ["MockingModuleOptions:Enabled"] = "true",
            ["GeexCoreModuleOptions:Redis:Hosts:0:Host"] = "127.0.0.1",
            ["GeexCoreModuleOptions:Redis:Hosts:0:Port"] = ushort.Parse(Setting("REDIS_PORT")).ToString(),
            ["GeexCoreModuleOptions:Redis:Password"] = "",
            ["GeexCoreModuleOptions:Redis:Database"] = redisDatabase.ToString(),
            ["BlobStorageModuleOptions:FileSystemStoragePath"] = Path.Combine(Output, "files"),
            ["BlobStorageModuleOptions:CacheStoragePath"] = Path.Combine(Output, "cache"),
            ["BackgroundJobModuleOptions:Disabled"] = "true",
            ["BackupsModuleOptions:Enabled"] = "false",
        };
        using var host = Geex.Tests.Program.CreateHostBuilder()
            .UseContentRoot(AppContext.BaseDirectory)
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(options))
            .ConfigureWebHost(web => web.UseTestServer())
            .Build();
        try
        {
            await host.StartAsync();
        }
        catch (Exception error) when (error.GetBaseException() is InvalidOperationException rejection)
        {
            return new Receipt(Rejection: rejection.Message);
        }

        try
        {
            if (probe == Probe.OpenShift)
            {
                using var setup = host.Services.CreateScope();
                var unit = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var receiving = unit.Attach(new Role("receiving", "收货复核"));
                var employee = unit.Create(new CreateUserRequest
                {
                    Username = "nightshift", Nickname = "夜班收货员", Password = Guid.NewGuid().ToString("N").ToMd5()
                });
                employee.AssignRoles(receiving.Id);
                await unit.Attach(new Message("夜班到货单", MessageSeverityType.Info)).DistributeAsync(employee.Id);
                await unit.SaveChanges();
            }
            using var scope = host.Services.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            if (probe != Probe.Reconcile)
            {
                var employee = work.Query<User>().Single(x => x.Username == "nightshift");
                using var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>().Change(employee.Id);
                var role = employee.Roles.Single(x => x.Code == "receiving");
                var inbox = await work.Request(new GetUnreadMessagesRequest());
                var message = inbox.Messages.Single(x => x.Title == "夜班到货单");
                return new Receipt(Shift: new Shift(employee.Id, employee.Nickname, role.Id, role.Name,
                    message.Id, message.Title, inbox.Receipts[message.Id]));
            }
            var payment = await work.Request(new GetPaymentRequest("DELIVERY-224"));
            if (payment is null) throw new InvalidOperationException("Reconciled payment not found.");
            var open = await work.Request(new GetPaymentRefundRequest("R-LOADING"));
            return new Receipt(null, new Ledger(payment.Id, payment.RequestNo, payment.ClientSn, payment.TradeNo,
                payment.Amount, payment.RefundedAmount, payment.ReservedRefundAmount, payment.RemainingRefundableAmount,
                open?.ClientSn, open?.Amount));
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
