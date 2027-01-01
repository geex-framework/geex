using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Geex.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using global::RabbitMQ.Client;

namespace MediatX.RabbitMQ.Tests;

public sealed partial class DistributedEventTests
{
    private sealed record PrintLabel(string Reference) : IDistributedEvent;
    private sealed record VoidLabel(string Reference) : IDistributedEvent;

    private sealed class Printer
    {
        public Channel<string> Printed { get; } = Channel.CreateUnbounded<string>();
        public Func<CancellationToken, Task> Print { get; init; } = _ => Task.CompletedTask;
        public Func<ValueTask> Flush { get; init; } = () => ValueTask.CompletedTask;

        public Task<string> Next() => Printed.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class PrintDesk(Printer printer) :
        IDistributedEventHandler<PrintLabel>, IDistributedEventHandler<VoidLabel>, IAsyncDisposable
    {
        public async Task Handle(PrintLabel request, CancellationToken cancellationToken)
        {
            await printer.Print(cancellationToken);
            await printer.Printed.Writer.WriteAsync(request.Reference, cancellationToken);
        }

        Task MediatR.INotificationHandler<VoidLabel>.Handle(VoidLabel request, CancellationToken cancellationToken) =>
            printer.Printed.Writer.WriteAsync("void-" + request.Reference, cancellationToken).AsTask();

        public ValueTask DisposeAsync() => printer.Flush();
    }

    private static IHost PrintingOffice(Printer printer, int ttl = 30_000, bool enabled = true, bool validateScopes = false,
        Action<MessageDispatcherOptions>? configure = null) =>
        new HostBuilder().UseDefaultServiceProvider(options => options.ValidateScopes = validateScopes)
            .ConfigureServices(services =>
            {
                services.AddSingleton(printer);
                services.AddScoped<PrintDesk>();
                services.AddMediatX().AddMediatXRabbitMQ(options =>
                {
                    Connect(options);
                    options.DeDuplicationEnabled = enabled;
                    options.DeDuplicationTTL = ttl;
                    options.EventHandlerTypes[typeof(PrintDesk)] = [typeof(PrintLabel), typeof(VoidLabel)];
                    configure?.Invoke(options);
                });
            }).Build();

    [Fact]
    public async Task AFailedFlushLeavesTheLabelEligibleForRedelivery()
    {
        var flushes = 0;
        var printer = new Printer
        {
            Flush = async () =>
            {
                await Task.Yield();
                if (Interlocked.Increment(ref flushes) == 1) throw new IOException("Printer offline");
            }
        };
        using var host = PrintingOffice(printer);
        await host.StartAsync();
        try
        {
            using var scope = _sender.CreateScope();
            var sender = scope.ServiceProvider.GetRequiredService<IMediator>();
            var label = new PrintLabel(Guid.NewGuid().ToString("N"));
            await sender.PublishDistributedEvent(label);
            Assert.Equal(label.Reference, await printer.Next());
            Assert.Equal(label.Reference, await printer.Next());
        }
        finally
        {
            await host.StopAsync();
        }
        Assert.Equal(2, flushes);
    }

    [Theory]
    [InlineData(true, 30_000)]
    [InlineData(false, 30_000)]
    [InlineData(true, 0)]
    public async Task DeduplicationBelongsToOneRouteAndOnlyRunsDuringAnEnabledWindow(bool enabled, int ttl)
    {
        var printer = new Printer();
        using var host = PrintingOffice(printer, ttl, enabled);
        await host.StartAsync();
        try
        {
            using var scope = _sender.CreateScope();
            var sender = scope.ServiceProvider.GetRequiredService<IMediator>();
            var label = new PrintLabel(Guid.NewGuid().ToString("N"));
            await sender.PublishDistributedEvent(label);
            await sender.PublishDistributedEvent(label);
            await sender.PublishDistributedEvent(new VoidLabel(label.Reference));

            Assert.Equal(label.Reference, await printer.Next());
            if (!enabled || ttl <= 0) Assert.Equal(label.Reference, await printer.Next());
            Assert.Equal("void-" + label.Reference, await printer.Next());
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task ALabelCanBeReprintedAfterTheDeduplicationWindow()
    {
        var printer = new Printer();
        using var host = PrintingOffice(printer, ttl: 100);
        await host.StartAsync();
        try
        {
            using var scope = _sender.CreateScope();
            var sender = scope.ServiceProvider.GetRequiredService<IMediator>();
            var label = new PrintLabel(Guid.NewGuid().ToString("N"));
            await sender.PublishDistributedEvent(label);
            await sender.PublishDistributedEvent(new VoidLabel(label.Reference));
            Assert.Equal(label.Reference, await printer.Next());
            Assert.Equal("void-" + label.Reference, await printer.Next());
            await Task.Delay(TimeSpan.FromMilliseconds(300));
            await sender.PublishDistributedEvent(label);
            Assert.Equal(label.Reference, await printer.Next());
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task ACanceledStartCanBeRetriedWithoutAddingAnExtraConsumer()
    {
        using var host = PrintingOffice(new Printer());
        var manager = host.Services.GetServices<IHostedService>().OfType<RequestsManager>().Single();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.StartAsync(new CancellationToken(true)));
        using var connection = Broker.CreateConnection();
        using var channel = connection.CreateModel();
        await manager.StartAsync(default);
        await manager.StartAsync(default);
        Assert.Equal(1u, channel.ConsumerCount(typeof(PrintDesk).TypeQueueName()));
        await manager.StopAsync(default);
        Assert.Equal(0u, channel.ConsumerCount(typeof(PrintDesk).TypeQueueName()));
    }

    [Fact]
    public async Task AHostedReceiverCanStartWithScopeValidationAndStopTwice()
    {
        using var host = PrintingOffice(new Printer(), validateScopes: true);
        await host.StartAsync();
        await host.StopAsync();
        await host.StopAsync();
        using var connection = Broker.CreateConnection();
        using var channel = connection.CreateModel();
        Assert.Equal(0u, channel.ConsumerCount(typeof(PrintDesk).TypeQueueName()));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ShutdownDrainsOrReturnsTheUnfinishedDelivery(bool abort, bool ignoresCancellation)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var printer = new Printer
        {
            Print = async token =>
            {
                entered.TrySetResult();
                await finish.Task.WaitAsync(TimeSpan.FromSeconds(20), ignoresCancellation ? CancellationToken.None : token);
            }
        };
        using var scope = _sender.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<IMediator>();
        var label = new PrintLabel(Guid.NewGuid().ToString("N"));
        using var host = PrintingOffice(printer);
        await host.StartAsync();
        try
        {
            await sender.PublishDistributedEvent(label);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var stop = host.StopAsync(deadline.Token);
            using var connection = Broker.CreateConnection();
            using var channel = connection.CreateModel();
            var queue = typeof(PrintDesk).TypeQueueName();
            while (channel.ConsumerCount(queue) != 0)
                await Task.Delay(25, deadline.Token);
            Assert.False(stop.IsCompleted);
            if (abort) deadline.Cancel();
            else finish.TrySetResult();
            await stop.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            finish.TrySetResult();
            await host.StopAsync();
        }

        var replacement = new Printer();
        using var nextHost = PrintingOffice(replacement);
        await nextHost.StartAsync();
        try
        {
            await sender.PublishDistributedEvent(new VoidLabel(label.Reference));
            if (abort) Assert.Equal(label.Reference, await replacement.Next());
            else Assert.Equal(label.Reference, await printer.Next());
            Assert.Equal("void-" + label.Reference, await replacement.Next());
        }
        finally
        {
            await nextHost.StopAsync();
        }
    }

    [Fact]
    public async Task RestoringADeletedQueueKeepsOneConsumerAndItsCompletedLabels()
    {
        var printer = new Printer();
        using var host = PrintingOffice(printer);
        await host.StartAsync();
        try
        {
            using var scope = _sender.CreateScope();
            var sender = scope.ServiceProvider.GetRequiredService<IMediator>();
            var label = new PrintLabel(Guid.NewGuid().ToString("N"));
            await sender.PublishDistributedEvent(label);
            await sender.PublishDistributedEvent(new VoidLabel("ready"));
            Assert.Equal(label.Reference, await printer.Next());
            Assert.Equal("void-ready", await printer.Next());

            using var connection = Broker.CreateConnection();
            using var channel = connection.CreateModel();
            var queue = typeof(PrintDesk).TypeQueueName();
            await DeleteQueueAndWaitForConsumer(connection, channel, queue);

            await sender.PublishDistributedEvent(label);
            await sender.PublishDistributedEvent(new VoidLabel(label.Reference));
            Assert.Equal("void-" + label.Reference, await printer.Next());
            Assert.Equal(1u, channel.ConsumerCount(queue));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task AFailedBindingLeavesNoRegisteredConsumersAndAllowsANewStart()
    {
        using var connection = Broker.CreateConnection();
        using var channel = connection.CreateModel();
        var broken = typeof(SpareDesk).TypeQueueName();
        var queue = typeof(PrintDesk).TypeQueueName();
        channel.QueueDeclare(broken, durable: true, exclusive: false, autoDelete: false);
        try
        {
            using var host = PrintingOffice(new Printer(), configure: options =>
                options.EventHandlerTypes[typeof(SpareDesk)] = [typeof(PrintLabel)]);
            var error = await Assert.ThrowsAsync<global::RabbitMQ.Client.Exceptions.OperationInterruptedException>(() => host.StartAsync());
            Assert.Equal(406, error.ShutdownReason.ReplyCode);
            Assert.Equal(0u, channel.ConsumerCount(broken));
            await host.StopAsync();
        }
        finally
        {
            channel.QueueDelete(broken);
        }

        using var replacement = PrintingOffice(new Printer());
        await replacement.StartAsync();
        Assert.Equal(1u, channel.ConsumerCount(queue));
        await replacement.StopAsync();
        Assert.Equal(0u, channel.ConsumerCount(queue));
    }

    private static async Task DeleteQueueAndWaitForConsumer(IConnection connection, IModel channel, string queue)
    {
        channel.QueueDelete(queue);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            await Task.Delay(50, deadline.Token);
            using var probe = connection.CreateModel();
            try
            {
                if (probe.ConsumerCount(queue) == 1) return;
            }
            catch (global::RabbitMQ.Client.Exceptions.OperationInterruptedException ex) when (ex.ShutdownReason.ReplyCode == 404)
            {
                // Passive declarations close the probing channel until the receiver has recreated the queue.
            }
        }
    }

    private sealed class SpareDesk;

    [Fact]
    public async Task RepeatedDeadLettersFromThisQueueAreNotRequeuedIndefinitely()
    {
        using var connection = Broker.CreateConnection();
        using var channel = connection.CreateModel();
        var queue = typeof(PrintDesk).TypeQueueName();
        var route = typeof(PrintLabel).TypeRoutingKey();
        var label = new PrintLabel(Guid.NewGuid().ToString("N"));
        var dead = channel.QueueDeclare().QueueName;
        channel.QueueBind(dead, Constants.MediatXDeadLetterExchangeName, "");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        async Task<BasicGetResult> Take(string name, bool autoAck)
        {
            while (true)
            {
                var delivery = channel.BasicGet(name, autoAck);
                if (delivery != null) return delivery;
                await Task.Delay(20, timeout.Token);
            }
        }

        using var setup = PrintingOffice(new Printer());
        await setup.StartAsync();
        await setup.StopAsync();
        // Only the broker can maintain its death history. Route four actual rejections back to this queue.
        channel.QueueBind(queue, Constants.MediatXDeadLetterExchangeName, "");
        var rejections = new List<object>();
        try
        {
            channel.BasicPublish(Constants.MediatXExchangeName, route, body: JsonSerializer.SerializeToUtf8Bytes(label));
            for (var i = 0; i < 4; i++)
            {
                var message = await Take(queue, false);
                var delivered = JsonSerializer.Deserialize<PrintLabel>(message.Body.Span);
                Assert.Equal(label, delivered);
                channel.BasicNack(message.DeliveryTag, multiple: false, requeue: false);
                var rejected = await Take(dead, true);
                var deadLetter = JsonSerializer.Deserialize<PrintLabel>(rejected.Body.Span);
                Assert.Equal(label, deadLetter);
                var history = Assert.IsAssignableFrom<IEnumerable<object>>(rejected.BasicProperties.Headers["x-death"]);
                var death = Assert.IsAssignableFrom<IDictionary<string, object>>(Assert.Single(history));
                var count = Assert.IsType<long>(death["count"]);
                Assert.Equal(i + 1L, count);
                rejections.Add(new { delivered, deadLetter, count });
            }
        }
        finally
        {
            channel.QueueUnbind(queue, Constants.MediatXDeadLetterExchangeName, "", null);
        }

        var attempts = 0;
        var printer = new Printer
        {
            Print = _ => Interlocked.Increment(ref attempts) == 1
                ? throw new IOException("Invalid label")
                : Task.CompletedTask
        };
        using var receiver = PrintingOffice(printer);
        await receiver.StartAsync();
        try
        {
            var failed = await Take(dead, true);
            var final = JsonSerializer.Deserialize<PrintLabel>(failed.Body.Span);
            Assert.Equal(label, final);
            Assert.Equal(1, attempts);
            await RecordDelivery(new { label, rejections, final, attempts });
        }
        finally
        {
            await receiver.StopAsync();
        }
    }

    [Fact]
    public async Task ConcurrentPublishersDispatchWholeMessagesOnTheSharedConnection()
    {
        using var connection = Broker.CreateConnection();
        using var channel = connection.CreateModel();
        var queue = channel.QueueDeclare().QueueName;
        channel.QueueBind(queue, Constants.MediatXExchangeName, typeof(UnhandledEvent).TypeRoutingKey());
        // Each body spans multiple frames on the test broker.
        var sent = Enumerable.Range(0, 16).Select(i => new UnhandledEvent($"{i}:" + new string((char)('A' + i), 160_000))).ToArray();
        await Parallel.ForEachAsync(sent, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (message, token) =>
        {
            using var scope = _sender.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediator>().Publish(message, token);
        });

        var remaining = sent.ToHashSet();
        var received = new List<UnhandledEvent>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (remaining.Count != 0)
        {
            if (channel.BasicGet(queue, true) is { } message)
            {
                var item = JsonSerializer.Deserialize<UnhandledEvent>(message.Body.Span)!;
                Assert.True(remaining.Remove(item));
                received.Add(item);
            }
            else await Task.Delay(25, deadline.Token);
        }

        static object Payload(UnhandledEvent item)
        {
            var bytes = Encoding.UTF8.GetBytes(item.Reference);
            return new { bytes = bytes.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
        }

        await RecordDelivery(new { sent = sent.Select(Payload), received = received.Select(Payload) });
    }
}
