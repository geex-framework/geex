# MediatX
[![NuGet](https://img.shields.io/nuget/dt/mediatx.svg)](https://www.nuget.org/packages/mediatx) 
[![NuGet](https://img.shields.io/nuget/vpre/mediatx.svg)](https://www.nuget.org/packages/mediatx)


MediatX provides [MediatR](https://github.com/jbogard/MediatR) Pipelines to transform mediator from In-process to Out-Of-Process messaging via RPC calls implemented with popular message dispatchers. 

## When you need MediatX. 

Mediatr is very good to implement some patterns like [CQRS](https://docs.microsoft.com/en-us/azure/architecture/patterns/cqrs)

Implementing CQRS in an in-process application does not bring to you all the power of the pattern but gives you the opportunity to have organized, easy to maintain code. When the application grow you may need to refactor your things to a microservices architecture.

Microservices and patterns like CQRS are very powerfull combination. In this scenario you will need to rewrite communication part to use some kind of out of process message dispatcher.

MediatX change Mediatr behaviour and let you decide which call needs to be in-process and which needs to be Out-of-process and dispatched remotely, via a configuration without changing a single row of your code.


## Versioning

MediatX follow MediatR versioning.

   
 ```
 MediatX v.12.x is for MediatR from 12.x
 MediatX v.9.0 is for MediatR from 9.x to 11.x
 ```
   
 

## Installation

You should install [MediatX with NuGet](https://www.nuget.org/packages/mediatx):

    Install-Package MediatX
    
Or via the .NET Core command line interface:

    dotnet add package MediatX

Either commands, from Package Manager Console or .NET Core CLI, will download and install MediatX and all required dependencies.


## Basic Configuration 

Configuring MediatX is an easy task. 
1) Add MediatX to services configuration via AddMediatX extension method. 

``` 
  services.AddMediatX(opt => ...
```

2) Decide what is the default behaviour, available options are 
   1) ***ImplicitLocal*** : all `mediator.Send()` calls will be delivered in-process unless further configuration. 
   2) ***ImplicitRemote*** : all `mediator.Send()` calls will be delivered out-of-process unless further configuration. 
   3) ***Explicit*** : you have the responsability do declare how to manage every single call. 


```
    services.AddMediatX(opt =>
    {
      opt.Behaviour = MediatXBehaviourEnum.Explicit;
    });
```


3) Configure calls delivery type according with you behaviour:

```
    services.AddMediatX(opt =>
    {
      opt.Behaviour = MediatXBehaviourEnum.Explicit;
      opt.SetAsRemoteRequest<MediatRRequest1>();
      opt.SetAsRemoteRequest<MediatRRequest2>();
      ....
    }
```


Of course you will have some processes with requests declared **Local** and other processes with same requests declared **Remote**. 


### Example of process with all local calls and some remote calls

```
    services.AddMediatX(opt =>
    {
      opt.Behaviour = MediatXBehaviourEnum.ImplicitLocal;
      opt.SetAsRemoteRequest<MediatRRequest1>();
      opt.SetAsRemoteRequest<MediatRRequest2>();
      opt.SetAsRemoteRequests(typeof(MediatRRequest2).Assembly); // All requests in an assembly
    });
```


A class may implement a local handler and a distributed handler for different events. The event type determines delivery. Local publication runs each matching local handler, including when using `PublishRequired`. Distributed publication goes through the configured dispatcher.

### Example of process with local handlers. 

```
    services.AddMediatX(opt =>
    {
      opt.Behaviour = MediatXBehaviourEnum.ImplicitLocal;
    });

```

### Example of process with remore handlers. 

```
    services.AddMediatX(opt =>
    {
      opt.Behaviour = MediatXBehaviourEnum.ImplicitRemote;
    });
```


# MediatX with RabbitMQ

See [RabbitMQ integration tests](TESTING.md) to verify delivery and fallback routing with an isolated broker.


## Installing MediatX RabbitMQ extension.

```
    Install-Package MediatX.RabbitMQ
```
    
Or via the .NET Core command line interface:

```
    dotnet add package MediatX.RabbitMQ
```

## Publishing and receiving distributed events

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

# MediatX with Kafka

## Installing MediatX Kafka extension.

```
    Install-Package MediatX.Kafka
```
    
Or via the .NET Core command line interface:

```
    dotnet add package MediatX.Kafka
```


## Configuring Kafka Extension. 

Once installed you need to configure Kafka extension. 

```
    services.AddMediatXKafkaMessageDispatcher(opt =>
    {
      opt.BootstrapServers = "localhost:9092";
    });
    services.ResolveMediatXCalls();
```

or if you prefer use appsettings configuration 

```
    services.AddMediatXKafkaMessageDispatcher(opt => context.Configuration.GetSection("kafka").Bind(opt));
    services.ResolveMediatXCalls();
```



# MediatX with Azure Message Queues

Coming soon. 
