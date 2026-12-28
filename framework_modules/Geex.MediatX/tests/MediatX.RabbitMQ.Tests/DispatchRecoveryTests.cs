using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace MediatX.RabbitMQ.Tests;

public sealed partial class DistributedEventTests
{
    // A single receiving clerk records stock by shipment reference. Only this journal survives a restart.
    private sealed class Warehouse(string journal, bool interrupt = false) : ReceivingDock
    {
        public override async Task Accept(ParcelDispatched parcel, CancellationToken cancellationToken)
        {
            var receipts = await Read(journal);
            if (!receipts.Any(x => x.Reference == parcel.Reference))
                await File.AppendAllTextAsync(journal, JsonSerializer.Serialize(parcel) + Environment.NewLine, cancellationToken);

            await base.Accept(parcel, cancellationToken);
            if (interrupt) await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public static async Task<ParcelDispatched[]> Read(string path) =>
            (await File.ReadAllLinesAsync(path)).Select(line => JsonSerializer.Deserialize<ParcelDispatched>(line)!).ToArray();
    }

    // The test terminates this process after the durable write, while the handler is still pending.
    private static async Task Main(string[] args)
    {
        if (args is not ["receive", var journal]) throw new ArgumentException("Use the isolated test runner.");
        var dock = new Warehouse(journal, interrupt: true);
        using var receiver = CreateReceiver(dock);
        await receiver.StartAsync();
        Console.WriteLine("ready");
        Console.WriteLine((await dock.NextArrival()).Reference);
        await Console.In.ReadLineAsync();
    }

    [Fact]
    public async Task AShipmentIsRedeliveredAfterACrashBeforeAcknowledgementWithoutCountingStockTwice()
    {
        var directory = Environment.GetEnvironmentVariable("GEEX_RABBITMQ_TEST_EVIDENCE")
            ?? Path.Combine(AppContext.BaseDirectory, ".test-evidence");
        Directory.CreateDirectory(directory);
        var journal = Path.Combine(directory, $"receipts-{Guid.NewGuid():N}.jsonl");
        await File.WriteAllTextAsync(journal, "");
        var first = new ParcelDispatched(Guid.NewGuid().ToString("N"), "宁波", 7m);
        var next = new ParcelDispatched(Guid.NewGuid().ToString("N"), "宁波", 2m);
        using var scope = _sender.CreateScope();
        var shipping = scope.ServiceProvider.GetRequiredService<IMediator>();
        await _receiver.StopAsync();
        _receiver.Dispose();
        var reopened = new Warehouse(journal);
        _receiver = CreateReceiver(reopened);

        using var worker = Process.Start(new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(DistributedEventTests).Assembly.Location, "receive", journal },
            RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Could not start the isolated receiver.");
        try
        {
            Assert.Equal("ready", await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)));
            await shipping.PublishDistributedEvent(first);
            Assert.Equal(first.Reference, await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.Equal(first, Assert.Single(await Warehouse.Read(journal)));
        }
        finally
        {
            if (!worker.HasExited) worker.Kill();
            await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        await _receiver.StartAsync();
        Assert.Equal(first, await reopened.NextArrival());
        await shipping.PublishDistributedEvent(next);
        Assert.Equal(next, await reopened.NextArrival());
        Assert.Equal(new[] { first, next }, await Warehouse.Read(journal));
    }
}
