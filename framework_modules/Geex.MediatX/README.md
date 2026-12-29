# MediatX

Geex v11 ships [MediatX and MediatX.RabbitMQ](../../scripts/pack-nuget.ps1).
Use [MediatX.IMediator](MediatX/IMediator.cs) to send a request to a local handler
or publish an event. The [mediator](MediatX/Mediator.cs) delegates requests,
streams and local events to MediatR. An event implementing `IDistributedEvent`
uses the configured dispatcher.

## Basic configuration

In a Geex application, [GeexModule](../Geex.Abstractions/src/GeexModule.cs)
registers handlers from the module assembly and configures MediatX. Put the
request and its handler in a registered module. To notify other processes,
publish a distributed event and configure RabbitMQ on the participating hosts.

In a standalone host with the handlers in the `Program` assembly, register
local handlers and the scoped mediator as follows.

```csharp
using MediatX;
using Microsoft.Extensions.DependencyInjection;

services.AddLogging();
services.AddMediatR(options => options.RegisterServicesFromAssembly(typeof(Program).Assembly));
services.AddMediatX();
```

A class may handle different local and distributed events. Each matching
local handler runs for a local publication, including `PublishRequired`.
For distributed events, use the RabbitMQ registration below in place of
the parameterless `AddMediatX()` call. See the [sender and receiver tests](tests/MediatX.RabbitMQ.Tests/DistributedEventTests.cs)
for separate host configurations.

## MediatX with RabbitMQ

Use the `MediatX.RabbitMQ` package from the same release as `MediatX`.
See [RabbitMQ integration tests](TESTING.md) to verify delivery and fallback
routing with an isolated broker.

### Publishing and receiving distributed events

In a Geex application, configure `GeexCoreModuleOptions.RabbitMq` and implement
`IDistributedEventHandler<ShipmentReleased>` on each subscriber in a registered
module. Publish an `IDistributedEvent` with `await work.Notify(shipment)`. The
runtime event type determines the route and serialized payload, including when
the event comes from a list of objects.

Publishing from a module that also consumes the event does not activate its local
subscribers. A pre-cancelled publication skips dispatch. Ordinary publication
logs handler or transport failures. Use `await mediator.PublishRequired(message)`
when a failure must reach the caller, including failures from nested events.
Direct `PublishDistributedEvent` also propagates transport errors. A completed
send does not confirm broker delivery. A database rollback cannot undo a send.

MediatX now delegates requests, streams and local notifications to MediatR.
When upgrading, rebuild dependents and inject `MediatX.IMediator` wherever code
relied on the concrete `MediatR.Mediator` base class. Move a `PublishCore`
override to a notification handler for event-specific logic or to a decorator
of `MediatX.IMediator` for cross-cutting behavior.

In a standalone host, register scoped or transient subscribers before calling
`AddMediatXRabbitMQ`. Each queue can then resolve its own handler even while
another subscriber's dependencies are unavailable.

```csharp
services.AddScoped<IEventHandler<ShipmentReleased>, ReceiveStock>();
services.AddScoped<IEventHandler<ShipmentReleased>, NotifyRecipient>();
services.AddMediatX(enableDistributedEvent: true).AddMediatXRabbitMQ(options =>
{
    configuration.GetSection("RabbitMQ").Bind(options);
    options.DeDuplicationEnabled = true;
    options.EventHandlerTypes[typeof(ReceiveStock)] = [typeof(ShipmentReleased)];
    options.EventHandlerTypes[typeof(NotifyRecipient)] = [typeof(ShipmentReleased)];
});
```

For a custom factory or a shared instance, register the concrete handler type
itself so that the receiver can resolve it directly. Looking up a handler through
a collection of interface registrations can construct all the subscribers.

Configure HostName, Port, VirtualHost, Username and Password for the target broker.
Give independent subscribers distinct queue names. A standalone publisher can
call `await mediator.PublishDistributedEvent(shipment)`.

The receiver shares one connection across its subscriptions. Allow one channel
per handler queue plus a topology channel. Each consumer prefetches one delivery
and resolves its handler in a new async service scope. A waiting handler holds up
its own queue on this instance. Other handler queues can continue. Additional
instances with the same queue name compete for deliveries.

The receiver acknowledges after the scope is disposed. Processing failures can
be requeued. A delivery already dead-lettered more than three times by this
queue goes back to the dead-letter exchange on failure. Ordinary requeue does
not increment that history. Connection recovery uses the RabbitMQ client.
A cancelled subscription or failed channel can be restored individually.
Shutdown stops consumption and drains active handlers until the host deadline.
At the deadline the connection returns unacknowledged deliveries to the broker.
A handler ignoring cancellation may still finish its business operation.

Use `AddMediatXRabbitMQ` to register the hosted receiver. When constructing
`RequestsManager` directly, pass the configured options, its logger and an
`IServiceScopeFactory`. Keep the publish connection separate. The dispatcher
serializes concurrent sends on its channel and releases it on disposal.

With deduplication enabled, a subscription suppresses repeated identical payloads
for the same route during its local window after successful handling. A failed
attempt remains eligible for redelivery. Keep the business operation idempotent
by shipment reference across processes, restarts and retries outside that window.
