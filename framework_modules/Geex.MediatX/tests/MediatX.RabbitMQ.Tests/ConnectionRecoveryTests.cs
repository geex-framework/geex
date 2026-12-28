using System.Net;
using System.Net.Sockets;
using Geex.Common;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using global::RabbitMQ.Client;

namespace MediatX.RabbitMQ.Tests;

public sealed partial class DistributedEventTests
{
    [Fact]
    public async Task AnInterruptedConsumerResumesWithoutSettlingTheOldDeliveryOnTheNewChannel()
    {
        // Disconnect only this receiver. The publisher and the observer keep their original broker connections.
        using var relay = new TcpListener(IPAddress.Loopback, 0);
        relay.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = timeout.Token;
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(token);
        var original = ForwardConnection(relay, interrupt.Token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var printer = new Printer
        {
            Print = async ct =>
            {
                if (Interlocked.Increment(ref attempts) != 1) return;
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                throw new IOException("The disconnected printer rejected the job");
            }
        };

        using var connection = Broker.CreateConnection();
        using var channel = connection.CreateModel();
        var queue = typeof(PrintDesk).TypeQueueName();
        using var host = PrintingOffice(printer, configure: options => options.Port = ((IPEndPoint)relay.LocalEndpoint).Port);
        Task recovered = Task.CompletedTask;
        try
        {
            await host.StartAsync(token);
            using var scope = _sender.CreateScope();
            var sender = scope.ServiceProvider.GetRequiredService<IMediator>();
            var label = new PrintLabel(Guid.NewGuid().ToString("N"));
            await sender.PublishDistributedEvent(label);
            await entered.Task.WaitAsync(token);
            await interrupt.CancelAsync();
            await original;
            while (channel.ConsumerCount(queue) != 0) await Task.Delay(25, token);
            recovered = ForwardConnection(relay, token);
            while (channel.ConsumerCount(queue) != 1) await Task.Delay(25, token);
            release.TrySetResult();
            Assert.Equal(label.Reference, await printer.Next());
            await sender.PublishDistributedEvent(new VoidLabel(label.Reference));
            Assert.Equal("void-" + label.Reference, await printer.Next());
            Assert.Equal(2, attempts);
            Assert.Equal(1u, channel.ConsumerCount(queue));
        }
        finally
        {
            release.TrySetResult();
            await host.StopAsync(token);
            await timeout.CancelAsync();
            await Task.WhenAll(original, recovered);
        }
        Assert.Equal(0u, channel.ConsumerCount(queue));
    }

    private static async Task ForwardConnection(TcpListener listener, CancellationToken cancellationToken)
    {
        try
        {
            using var receiver = await listener.AcceptTcpClientAsync(cancellationToken);
            using var broker = new TcpClient();
            await broker.ConnectAsync(IPAddress.Loopback, Broker.Port, cancellationToken);
            using var client = receiver.GetStream();
            using var server = broker.GetStream();
            await Task.WhenAll(client.CopyToAsync(server, cancellationToken), server.CopyToAsync(client, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }
}
