using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MediatX.RabbitMQ.Tests;

public sealed class MediatorRoutingTests
{
    private sealed record Dispatch(int Number) : IDistributedEvent;
    private sealed record Received(int Number) : IEvent;
    private sealed record ReadNumber(int Number) : IRequest<int>;
    private sealed record Finish : IRequest;
    private sealed record Updates(int Number) : MediatR.IStreamRequest<int>;

    private sealed class External : IExternalMessageDispatcher
    {
        public List<(string Route, IEvent Payload, CancellationToken Token)> Sent { get; } = [];
        public Exception? Failure { get; set; }

        public Task Notify<TRequest>(string routingKey, TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IEvent
        {
            Sent.Add((routingKey, request, cancellationToken));
            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BothPublisherOverloadsBypassLocalActivationAndForwardTheToken(bool logging)
    {
        var sender = new External();
        var registration = new ServiceCollection();
        if (logging) registration.AddLogging();
        using var services = registration.AddSingleton<IExternalMessageDispatcher>(sender)
            .AddTransient<MediatR.INotificationHandler<Dispatch>>(_ => throw new IOException("Offline subscriber"))
            .AddMediatX(true).BuildServiceProvider();
        using var scope = services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        MediatR.IPublisher publisher = mediator;
        using var source = new CancellationTokenSource();
        var message = new Dispatch(11);

        await publisher.Publish<IEvent>(message, source.Token);
        await publisher.Publish((object)message, source.Token);
        await mediator.PublishRequired(message, source.Token);

        Assert.Equal(3, sender.Sent.Count);
        Assert.All(sender.Sent, delivery =>
        {
            Assert.Equal(typeof(Dispatch).TypeRoutingKey(), delivery.Route);
            Assert.Same(message, delivery.Payload);
            Assert.Equal(source.Token, delivery.Token);
        });

        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publisher.Publish(message, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publisher.Publish((object)message, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => mediator.PublishRequired(message, source.Token));
        Assert.Equal(3, sender.Sent.Count);
    }

    [Fact]
    public async Task RequiredAndDirectDispatchReportTheOriginalFailureWithoutChangingOrdinaryPublication()
    {
        var failure = new IOException("Transport unavailable");
        var sender = new External { Failure = failure };
        using var services = new ServiceCollection().AddLogging().AddSingleton<IExternalMessageDispatcher>(sender)
            .AddMediatX(true).BuildServiceProvider();
        using var scope = services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var message = new Dispatch(11);

        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => mediator.PublishRequired(message)));
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => mediator.PublishDistributedEvent(message)));
        await mediator.Publish(message);
        Assert.Equal(3, sender.Sent.Count);
    }

    [Fact]
    public async Task DisabledDistributionDoesNotFallBackToLocalSubscribers()
    {
        using var services = new ServiceCollection().AddLogging()
            .AddTransient<MediatR.INotificationHandler<Dispatch>>(_ => throw new IOException("Local activation"))
            .AddMediatX().BuildServiceProvider();
        using var scope = services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var message = new Dispatch(7);
        await mediator.Publish(message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => mediator.PublishRequired(message));
        await Assert.ThrowsAsync<InvalidOperationException>(() => mediator.PublishDistributedEvent(message));
    }

    [Fact]
    public async Task LocalPublicationPreservesOrderAndReportsInvalidInputsAndActivationErrors()
    {
        var calls = new List<int>();
        var failure = new IOException("Missing local dependency");
        using var services = new ServiceCollection().AddLogging().AddMediatX()
            .AddSingleton<MediatR.INotificationHandler<Received>>(new Receiver(1, calls))
            .AddSingleton<MediatR.INotificationHandler<Received>>(new Receiver(2, calls))
            .AddTransient<MediatR.INotificationHandler<Missing>>(_ => throw failure)
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        await mediator.Publish(new Received(11));
        await mediator.Publish((object)new Received(7));
        Assert.Equal([11, 22, 7, 14], calls);
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => mediator.Publish(new Missing())));
        await Assert.ThrowsAsync<ArgumentException>(() => mediator.Publish(new object()));
        await Assert.ThrowsAsync<ArgumentNullException>(() => mediator.Publish((object)null!));
    }

    private sealed record Missing : IEvent;

    private sealed class Receiver(int scale, List<int> calls) : IEventHandler<Received>
    {
        public async Task Handle(Received notification, CancellationToken cancellationToken)
        {
            await Task.Yield();
            calls.Add(scale * notification.Number);
        }
    }

    [Fact]
    public async Task RequestAndStreamOverloadsUseTheRegisteredHandlers()
    {
        var handler = new Reader();
        using var services = new ServiceCollection().AddLogging().AddMediatX()
            .AddSingleton<MediatR.IRequestHandler<ReadNumber, int>>(handler)
            .AddSingleton<MediatR.IRequestHandler<Finish>>(handler)
            .AddSingleton<MediatR.IStreamRequestHandler<Updates, int>>(handler)
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        Assert.Equal(11, await mediator.Send(new ReadNumber(11)));
        Assert.Equal(7, await mediator.Send((object)new ReadNumber(7)));
        await mediator.Send(new Finish());
        Assert.Equal(1, handler.Finishes);
        Assert.Equal(11, await ReadOne(mediator.CreateStream(new Updates(11))));
        Assert.Equal(7, await ReadOne(mediator.CreateStream((object)new Updates(7))));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => mediator.Send(new ReadNumber(1), cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await ReadOne(mediator.CreateStream(new Updates(1), cancel.Token)));

        static async Task<T> ReadOne<T>(IAsyncEnumerable<T> source)
        {
            await using var items = source.GetAsyncEnumerator();
            Assert.True(await items.MoveNextAsync());
            var first = items.Current;
            Assert.False(await items.MoveNextAsync());
            return first;
        }
    }

    private sealed class Reader : IRequestHandler<ReadNumber, int>, IRequestHandler<Finish>,
        MediatR.IStreamRequestHandler<Updates, int>
    {
        public int Finishes { get; private set; }

        public Task<int> Handle(ReadNumber request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(request.Number);
        }

        public Task Handle(Finish request, CancellationToken cancellationToken)
        {
            Finishes++;
            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<int> Handle(Updates request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return request.Number;
        }
    }
}
