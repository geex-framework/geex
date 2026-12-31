using System.Text.Json;
using Geex;
using Geex.Common;
using Geex.Storage;
using global::RabbitMQ.Client;
using Microsoft.Extensions.Options;
using Volo.Abp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.Entities;
using Xunit;

namespace MediatX.RabbitMQ.Tests;

public sealed class ShippingEntryModule : GeexEntryModule<ShippingEntryModule> { }

public sealed partial class DistributedEventTests
{
    private static async Task<IMongoDatabase> ShippingDatabase()
    {
        if (!ushort.TryParse(Environment.GetEnvironmentVariable("GEEX_RABBITMQ_TEST_MONGO_PORT"), out var port) || port == 0)
            throw new InvalidOperationException("Use the isolated MongoDB replica set described in Geex.MediatX/TESTING.md.");

        var settings = MongoClientSettings.FromConnectionString($"mongodb://127.0.0.1:{port}/?replicaSet=rs0");
        await DB.InitAsync(Broker.VirtualHost, settings);
        return DB.Database(Broker.VirtualHost);
    }

    public sealed record ShipmentReleased(string Reference, string Recipient, int Quantity) : IDistributedEvent
    {
        public string Reference { get; } = Reference;
        public string Recipient { get; } = Recipient;
        public int Quantity { get; } = Quantity;
    }

    [BsonIgnoreExtraElements]
    public sealed record Receipt(string Reference, int Quantity);

    [BsonIgnoreExtraElements]
    public sealed record Notice(string Reference, string Recipient);

    public sealed class ReceiveStock(IMongoCollection<Receipt> receipts) : IDistributedEventHandler<ShipmentReleased>
    {
        public Task Handle(ShipmentReleased shipment, CancellationToken cancellationToken) =>
            receipts.InsertOneAsync(new Receipt(shipment.Reference, shipment.Quantity), cancellationToken: cancellationToken);
    }

    public sealed class NotifyRecipient(IMongoCollection<Notice> notices, NotificationOutage outage)
        : IDistributedEventHandler<ShipmentReleased>
    {
        public async Task Handle(ShipmentReleased shipment, CancellationToken cancellationToken)
        {
            await outage.BeforeNotify(shipment);
            if (shipment.Reference == outage.Reference && outage.Failed.TrySetResult(shipment))
            {
                await Task.Yield();
                throw new IOException("The recipient service is temporarily unavailable.");
            }

            await notices.InsertOneAsync(new Notice(shipment.Reference, shipment.Recipient), cancellationToken: cancellationToken);
        }
    }

    public sealed class NotificationOutage(string reference)
    {
        public Func<ShipmentReleased, Task> BeforeNotify { get; init; } = _ => Task.CompletedTask;
        public string Reference { get; } = reference;
        public TaskCompletionSource Unavailable { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ShipmentReleased> Failed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _online;

        public IMongoCollection<Notice> Connect(IMongoCollection<Notice> store)
        {
            if (_online) return store;
            Unavailable.TrySetResult();
            throw new IOException("The notification store is offline.");
        }

        public void Restore() => _online = true;
    }

    private static IHost ReceivingOffice(bool registerFromModule, IMongoCollection<Receipt> receipts,
        IMongoCollection<Notice> notices, NotificationOutage outage, Type? only = null) =>
        new HostBuilder().ConfigureServices(services =>
        {
            services.AddSingleton(receipts);
            services.AddScoped(_ => outage.Connect(notices));
            services.AddSingleton(outage);
            services.AddScoped<IUnitOfWork>(provider => new GeexDbContext(provider));
            if (registerFromModule)
            {
                services.AddSingleton(services.AddGraphQL());
                services.AddSingleton(new GeexCoreModuleOptions
                {
                    AppName = "Receiving",
                    RabbitMq = new()
                    {
                        HostName = Broker.HostName, Port = Broker.Port, VirtualHost = Broker.VirtualHost,
                        Username = Broker.UserName, Password = Broker.Password
                    }
                });
                services.AddApplication<ShippingEntryModule>();
                if (only != null)
                    services.PostConfigure<MessageDispatcherOptions>(options =>
                        options.EventHandlerTypes = new() { [only] = options.EventHandlerTypes[only] });
                return;
            }

            services.AddScoped<IEventHandler<ShipmentReleased>, ReceiveStock>();
            services.AddScoped<IEventHandler<ShipmentReleased>, NotifyRecipient>();
            services.AddMediatX(enableDistributedEvent: true).AddMediatXRabbitMQ(options =>
            {
                Connect(options);
                options.DeDuplicationEnabled = true;
                options.DeDuplicationTTL = 30_000;
                options.SerializerSettings = JsonExtension.DefaultSerializeSettings;
                options.EventHandlerTypes[typeof(ReceiveStock)] = [typeof(ShipmentReleased)];
                options.EventHandlerTypes[typeof(NotifyRecipient)] = [typeof(ShipmentReleased)];
            });
        }).Build();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailedNoticeIsRetriedWithoutBookingTheShipmentTwice(bool registerFromModule)
    {
        var database = await ShippingDatabase();
        var receipts = database.GetCollection<Receipt>("receipts");
        var notices = database.GetCollection<Notice>("notices");
        var first = new ShipmentReleased(Guid.NewGuid().ToString("N"), "西安分店", 11);
        var next = new ShipmentReleased(Guid.NewGuid().ToString("N"), "青岛分店", 7);
        var outage = new NotificationOutage(first.Reference);
        using var office = ReceivingOffice(registerFromModule, receipts, notices, outage);

        var shipments = new[] { first, next };
        var ids = shipments.Select(x => x.Reference).ToArray();
        Receipt? bookedBeforeRecovery = null;
        List<Receipt> stock;
        List<Notice> sent;
        await office.StartAsync();
        try
        {
            using var scope = _sender.CreateScope();
            var shipping = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await shipping.Notify(first);
            await outage.Unavailable.Task.WaitAsync(TimeSpan.FromSeconds(10));
            bookedBeforeRecovery = await WaitFor(receipts.Find(r => r.Reference == first.Reference));
            Assert.Equal(new Receipt(first.Reference, first.Quantity), bookedBeforeRecovery);
            Assert.False(await notices.Find(n => n.Reference == first.Reference).AnyAsync());
            outage.Restore();
            Assert.Equal(first, await outage.Failed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            await WaitFor(notices.Find(n => n.Reference == first.Reference));
            // The next shipment follows the repeated dispatch on the same connection.
            await shipping.Mediator.PublishDistributedEvent(first);
            await shipping.Notify(next);
            await WaitFor(receipts.Find(r => r.Reference == next.Reference));
            await WaitFor(notices.Find(n => n.Reference == next.Reference));
        }
        finally
        {
            await office.StopAsync();
            stock = await receipts.Find(Builders<Receipt>.Filter.In(r => r.Reference, ids)).ToListAsync();
            sent = await notices.Find(Builders<Notice>.Filter.In(n => n.Reference, ids)).ToListAsync();
            await File.WriteAllTextAsync(Path.Combine(ReceivingEvidence(), $"shipment-{first.Reference}.json"),
                JsonSerializer.Serialize(new { registerFromModule, shipments, bookedBeforeRecovery, stock, sent }));
        }

        Assert.Equal(shipments.Select(x => new Receipt(x.Reference, x.Quantity)).OrderBy(x => x.Reference),
            stock.OrderBy(x => x.Reference));
        Assert.Equal(shipments.Select(x => new Notice(x.Reference, x.Recipient)).OrderBy(x => x.Reference),
            sent.OrderBy(x => x.Reference));
    }

    private static async Task<T> WaitFor<T>(IFindFluent<T, T> query) where T : class
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            if (await query.FirstOrDefaultAsync(deadline.Token) is { } row) return row;
            await Task.Delay(50, deadline.Token);
        }
    }

    [Theory]
    [InlineData("typed", false)]
    [InlineData("object", false)]
    [InlineData("interface", false)]
    [InlineData("required", false)]
    [InlineData("direct", false)]
    [InlineData("typed", true)]
    [InlineData("object", true)]
    public async Task AnOfficeCanDispatchWhileItsOwnNotificationStoreIsOffline(string route, bool online)
    {
        var db = await ShippingDatabase();
        var stock = db.GetCollection<Receipt>("receipts");
        var notices = db.GetCollection<Notice>("notices");
        var shipment = new ShipmentReleased(Guid.NewGuid().ToString("N"), "西安分店", 11);
        var outage = new NotificationOutage("no-handler-failure");
        if (online) outage.Restore();
        using var office = ReceivingOffice(true, stock, notices, outage);
        var options = office.Services.GetRequiredService<IOptions<MessageDispatcherOptions>>().Value;
        Assert.Equal(Broker.VirtualHost, options.VirtualHost);
        Assert.Equal(Broker.Port, options.Port);
        Assert.Contains(typeof(ShipmentReleased), options.EventHandlerTypes[typeof(ReceiveStock)]);
        Assert.Contains(typeof(ShipmentReleased), options.EventHandlerTypes[typeof(NotifyRecipient)]);

        await office.StartAsync();
        try
        {
            using var connection = Broker.CreateConnection();
            using var witness = connection.CreateModel();
            var queue = witness.QueueDeclare().QueueName;
            witness.QueueBind(queue, Constants.MediatXExchangeName, typeof(ShipmentReleased).TypeRoutingKey());
            using var scope = office.Services.CreateScope();
            var shipping = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await (route switch
            {
                "typed" => shipping.Notify(shipment),
                "object" => shipping.Notify((object)shipment),
                "interface" => shipping.Notify<IEvent>(shipment),
                "required" => shipping.Mediator.PublishRequired(shipment),
                "direct" => shipping.Mediator.PublishDistributedEvent(shipment),
                _ => throw new ArgumentOutOfRangeException(nameof(route))
            });

            var published = await ReadDispatch(witness, queue);
            Assert.Equal(shipment, published);
            var booked = await WaitFor(stock.Find(row => row.Reference == shipment.Reference));
            Assert.Equal(new Receipt(shipment.Reference, shipment.Quantity), booked);
            var query = notices.Find(row => row.Reference == shipment.Reference);
            if (!online)
            {
                await outage.Unavailable.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False(await query.AnyAsync());
                outage.Restore();
            }
            var sent = await WaitFor(query);
            Assert.Equal(new Notice(shipment.Reference, shipment.Recipient), sent);
            Assert.Single(await query.ToListAsync());
            Assert.Null(witness.BasicGet(queue, true));
            await File.WriteAllTextAsync(Path.Combine(ReceivingEvidence(), $"office-{shipment.Reference}.json"),
                JsonSerializer.Serialize(new { route, online, shipment, published, booked, sent }));
        }
        finally
        {
            outage.Restore();
            await office.StopAsync();
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AWaitingNotificationDoesNotBlockTheNextStockReceipt(bool wait, bool separateHosts)
    {
        var db = await ShippingDatabase();
        var stock = db.GetCollection<Receipt>("receipts");
        var notices = db.GetCollection<Notice>("notices");
        var first = new ShipmentReleased(Guid.NewGuid().ToString("N"), "西安分店", 11);
        var next = new ShipmentReleased(Guid.NewGuid().ToString("N"), "青岛分店", 7);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!wait) release.SetResult();
        var attempts = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var outage = new NotificationOutage("no-handler-failure")
        {
            BeforeNotify = async shipment =>
            {
                if (shipment != first && shipment != next) return;
                attempts.Enqueue(shipment.Reference);
                if (shipment != first) return;
                entered.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
        };
        outage.Restore();
        using var office = ReceivingOffice(true, stock, notices, outage, separateHosts ? typeof(ReceiveStock) : null);
        using var alerts = separateHosts ? ReceivingOffice(true, stock, notices, outage, typeof(NotifyRecipient)) : null;
        await office.StartAsync();
        try
        {
            if (alerts != null) await alerts.StartAsync();
            using var connection = Broker.CreateConnection();
            using var witness = connection.CreateModel();
            var queue = witness.QueueDeclare().QueueName;
            witness.QueueBind(queue, Constants.MediatXExchangeName, typeof(ShipmentReleased).TypeRoutingKey());

            using var scope = _sender.CreateScope();
            var shipping = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await shipping.Notify(first);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await shipping.Notify(next);
            Assert.Equal(first, await ReadDispatch(witness, queue));
            Assert.Equal(next, await ReadDispatch(witness, queue));
            var receipts = stock.Find(Builders<Receipt>.Filter.In(r => r.Reference, new[] { first.Reference, next.Reference }));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var booked = await receipts.ToListAsync();
            while (booked.Count < 2 && !deadline.IsCancellationRequested)
            {
                await Task.Delay(50);
                booked = await receipts.ToListAsync();
            }
            var beforeRelease = attempts.ToArray();
            release.TrySetResult();

            var firstNotice = await WaitFor(notices.Find(r => r.Reference == first.Reference));
            var nextNotice = await WaitFor(notices.Find(r => r.Reference == next.Reference));
            Assert.Equal(new Notice(first.Reference, first.Recipient), firstNotice);
            Assert.Equal(new Notice(next.Reference, next.Recipient), nextNotice);
            Assert.Equal([first.Reference, next.Reference], attempts.ToArray());
            await WaitFor(stock.Find(r => r.Reference == next.Reference));
            var finalStock = await receipts.ToListAsync();
            await File.WriteAllTextAsync(Path.Combine(ReceivingEvidence(), $"waiting-{first.Reference}.json"),
                JsonSerializer.Serialize(new { wait, separateHosts, beforeRelease, booked, finalStock, firstNotice, nextNotice }));
            if (wait) Assert.Equal([first.Reference], beforeRelease);
            Assert.Equal(2, finalStock.Count);
            Assert.Contains(new Receipt(next.Reference, 7), booked);
            Assert.Contains(new Receipt(first.Reference, 11), booked);
        }
        finally
        {
            release.TrySetResult();
            if (alerts != null) await alerts.StopAsync();
            await office.StopAsync();
        }
    }

    private static async Task<ShipmentReleased> ReadDispatch(IModel channel, string queue)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            if (channel.BasicGet(queue, true) is { } delivery)
                return JsonSerializer.Deserialize<ShipmentReleased>(delivery.Body.Span, JsonExtension.DefaultSerializeSettings)!;
            await Task.Delay(50, deadline.Token);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AParcelDispatchedThroughTheUnitOfWorkReachesTheReceivingDock(bool fromEventList)
    {
        await ShippingDatabase();
        var sent = new ParcelDispatched(Guid.NewGuid().ToString("N"), "杭州", 3.75m);
        var sentAt = DateTimeOffset.UtcNow;
        using (var scope = _sender.CreateScope())
        {
            var shipping = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            if (fromEventList)
                await shipping.Notify((object)sent);
            else
                await shipping.Notify(sent);
        }

        var received = await _dock.NextArrival();
        var receivedAt = DateTimeOffset.UtcNow;
        Assert.Equal(sent, received);
        await RecordDelivery(new { fromEventList, sentAt, sent, receivedAt, received });
    }
}
