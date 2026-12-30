using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Geex;
using Geex.Common;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using global::RabbitMQ.Client;
using global::RabbitMQ.Client.Events;

namespace MediatX.RabbitMQ.Tests;

public sealed partial class DistributedEventTests : IAsyncLifetime
{
    public sealed record ParcelDispatched(string Reference, string Destination, decimal Weight) : IDistributedEvent;
    public sealed record UnhandledEvent(string Reference) : IDistributedEvent;

    public class ReceivingDock
    {
        private readonly Channel<ParcelDispatched> _arrivals = Channel.CreateUnbounded<ParcelDispatched>();

        private Func<ParcelDispatched, Task>? _outage;

        public Task<ParcelDispatched> RejectNextArrival(bool asynchronous)
        {
            var rejected = new TaskCompletionSource<ParcelDispatched>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task Reject(ParcelDispatched parcel)
            {
                rejected.SetResult(parcel);
                throw new IOException("Receiving dock temporarily unavailable.");
            }
            async Task RejectAfterAwait(ParcelDispatched parcel)
            {
                await Task.Yield();
                await Reject(parcel);
            }

            Interlocked.Exchange(ref _outage, asynchronous ? RejectAfterAwait : Reject);
            return rejected.Task;
        }

        public virtual Task Accept(ParcelDispatched parcel, CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _outage, null) is { } outage)
                return outage(parcel);

            return _arrivals.Writer.WriteAsync(parcel, cancellationToken).AsTask();
        }

        public Task<ParcelDispatched> NextArrival() =>
            _arrivals.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }

    public sealed class ParcelHandler(ReceivingDock dock) : IDistributedEventHandler<ParcelDispatched>
    {
        public Task Handle(ParcelDispatched notification, CancellationToken cancellationToken) =>
            dock.Accept(notification, cancellationToken);
    }

    private static readonly ConnectionFactory Broker = ReadBroker();
    private IHost _receiver;
    private readonly ServiceProvider _sender;
    private readonly ReceivingDock _dock = new();

    private static string ReceivingEvidence()
    {
        var directory = Environment.GetEnvironmentVariable("GEEX_RABBITMQ_TEST_EVIDENCE")
            ?? Path.Combine(AppContext.BaseDirectory, ".test-evidence");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static Task RecordDelivery(object observation, [CallerMemberName] string testCase = "") =>
        File.WriteAllTextAsync(Path.Combine(ReceivingEvidence(), $"delivery-{Guid.NewGuid():N}.json"),
            JsonSerializer.Serialize(new { testCase, observations = new[] { observation } }));

    private static ConnectionFactory ReadBroker()
    {
        var vhost = Environment.GetEnvironmentVariable("GEEX_RABBITMQ_TEST_VHOST");
        var password = Environment.GetEnvironmentVariable("GEEX_RABBITMQ_TEST_PASSWORD");
        if (vhost?.StartsWith("geex_test_", StringComparison.Ordinal) != true || string.IsNullOrEmpty(password) ||
            !ushort.TryParse(Environment.GetEnvironmentVariable("GEEX_RABBITMQ_TEST_PORT"), out var port) || port == 0)
            throw new InvalidOperationException("Use the isolated RabbitMQ test broker described in Geex.MediatX/TESTING.md.");

        return new ConnectionFactory
        {
            HostName = "127.0.0.1", Port = port, VirtualHost = vhost, UserName = "geex_test", Password = password
        };
    }

    public DistributedEventTests()
    {
        _receiver = CreateReceiver(_dock);
        // The publisher has no local handlers that could satisfy the delivery assertion.
        _sender = new ServiceCollection().AddLogging().AddMediatX(enableDistributedEvent: true)
            .AddScoped<IUnitOfWork>(services => new GeexDbContext(services))
            .AddMediatXRabbitMQ(Connect).BuildServiceProvider();
    }

    private static void Connect(MessageDispatcherOptions options)
    {
        options.HostName = Broker.HostName;
        options.Port = Broker.Port;
        options.VirtualHost = Broker.VirtualHost;
        options.Username = Broker.UserName;
        options.Password = Broker.Password;
    }

    private static IHost CreateReceiver(ReceivingDock dock) =>
        new HostBuilder().ConfigureServices(services =>
        {
            services.AddSingleton(dock);
            services.AddScoped<IEventHandler<ParcelDispatched>, ParcelHandler>();
            services.AddMediatX().AddMediatXRabbitMQ(options =>
            {
                Connect(options);
                options.EventHandlerTypes[typeof(ParcelHandler)] = [typeof(ParcelDispatched)];
            });
        }).Build();

    public Task InitializeAsync() => _receiver.StartAsync();

    public async Task DisposeAsync()
    {
        await _sender.DisposeAsync();
        await _receiver.StopAsync();
        _receiver.Dispose();
    }

    [Fact]
    public async Task PublishedEventReachesTheRemoteHandlerWithItsOriginalPayload()
    {
        var sent = new ParcelDispatched(Guid.NewGuid().ToString("N"), "成都", 23.75m);
        using var scope = _sender.CreateScope();
        var sentAt = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<IMediator>().PublishDistributedEvent(sent);
        var received = await _dock.NextArrival();
        var receivedAt = DateTimeOffset.UtcNow;
        Assert.Equal(sent, received);
        await RecordDelivery(new { sentAt, sent, receivedAt, received });
    }

    [Fact]
    public async Task AReturningSubscriberReceivesTheDispatchPublishedWhileItWasOffline()
    {
        await _receiver.StopAsync();
        _receiver.Dispose();
        var offlineAt = DateTimeOffset.UtcNow;
        var reopened = new ReceivingDock();
        _receiver = CreateReceiver(reopened);

        var sent = new ParcelDispatched(Guid.NewGuid().ToString("N"), "武汉", 7.25m);
        var sentAt = DateTimeOffset.UtcNow;
        using (var scope = _sender.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IMediator>().PublishDistributedEvent(sent);

        var restartingAt = DateTimeOffset.UtcNow;
        await _receiver.StartAsync();
        var received = await reopened.NextArrival();
        var receivedAt = DateTimeOffset.UtcNow;
        Assert.Equal(sent, received);
        await RecordDelivery(new { offlineAt, sentAt, sent, restartingAt, receivedAt, received });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATemporaryReceivingFailureDoesNotLoseTheParcelOrBlockTheNextDispatch(bool asynchronous)
    {
        var rejected = _dock.RejectNextArrival(asynchronous);
        var first = new ParcelDispatched(Guid.NewGuid().ToString("N"), "苏州", 12.5m);
        var next = new ParcelDispatched(Guid.NewGuid().ToString("N"), "合肥", 1.75m);
        using var scope = _sender.CreateScope();
        var shipping = scope.ServiceProvider.GetRequiredService<IMediator>();

        var sentAt = DateTimeOffset.UtcNow;
        await shipping.PublishDistributedEvent(first);
        var failed = await rejected.WaitAsync(TimeSpan.FromSeconds(10));
        var failedAt = DateTimeOffset.UtcNow;
        Assert.Equal(first, failed);
        var redelivered = await _dock.NextArrival();
        var redeliveredAt = DateTimeOffset.UtcNow;
        Assert.Equal(first, redelivered);

        var nextSentAt = DateTimeOffset.UtcNow;
        await shipping.PublishDistributedEvent(next);
        var received = await _dock.NextArrival();
        var receivedAt = DateTimeOffset.UtcNow;
        Assert.Equal(next, received);
        await RecordDelivery(new
        {
            asynchronous, sentAt, first, failedAt, failed, redeliveredAt, redelivered, nextSentAt, next, receivedAt, received
        });
    }

    [Fact]
    public async Task EventWithoutASubscriberCanBeRecoveredFromTheFallbackQueue()
    {
        using var connection = Broker.CreateConnection();
        using var channel = connection.CreateModel();
        var fallback = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = new EventingBasicConsumer(channel);
        consumer.Received += (_, delivery) => fallback.TrySetResult(delivery.Body.ToArray());
        channel.BasicConsume(Constants.MediatXFallbackQueueName, autoAck: true, consumer);

        var sent = new UnhandledEvent(Guid.NewGuid().ToString("N"));
        using var scope = _sender.CreateScope();
        var sentAt = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<IMediator>().PublishDistributedEvent(sent);
        var payload = await fallback.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var receivedAt = DateTimeOffset.UtcNow;
        var received = JsonSerializer.Deserialize<UnhandledEvent>(payload);
        Assert.Equal(sent, received);
        await RecordDelivery(new { sentAt, sent, receivedAt, received });
    }
}
