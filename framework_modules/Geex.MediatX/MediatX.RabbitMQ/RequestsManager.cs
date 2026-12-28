using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace MediatX.RabbitMQ
{
    /// <summary>
    /// The RequestsManager class is responsible for managing requests and events in a distributed system. It implements the IHostedService interface.
    /// </summary>
    public class RequestsManager : IHostedService
    {
        /// <summary>
        /// Represents the logger for the RequestsManager class.
        /// </summary>
        /// <typeparam name="RequestsManager">The type of the class using the logger.</typeparam>
        private readonly ILogger<RequestsManager> _logger;

        /// <summary>
        /// The private readonly field that holds an instance of the IMediatX interface.
        /// </summary>
        private readonly IMediator _mediatx;

        /// <summary>
        /// Represents a service provider.
        /// </summary>
        private readonly IServiceProvider _provider;

        /// <summary>
        /// Represents a private instance of an IConnection object.
        /// </summary>
        private IConnection _connection = null;

        /// <summary>
        /// Represents the channel used for communication.
        /// </summary>
        private IModel _channel = null;

        /// <summary>
        /// Represents the options for the message dispatcher.
        /// </summary>
        private readonly MessageDispatcherOptions _options;

        /// <summary>
        /// Constructs a new instance of the RequestsManager class.
        /// </summary>
        /// <param name="options">The options for the message dispatcher.</param>
        /// <param name="logger">The logger to be used for logging.</param>
        /// <param name="mediatx">The object responsible for coordinating requests.</param>
        /// <param name="provider">The service provider for resolving dependencies.</param>
        public RequestsManager(IOptions<MessageDispatcherOptions> options, ILogger<RequestsManager> logger, IMediator mediatx, IServiceProvider provider)
        {
            this._options = options.Value;
            this._logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this._mediatx = mediatx;
            this._provider = provider;
        }

        /// <summary>
        /// Starts the asynchronous process of connecting to RabbitMQ and consuming messages from queues.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (_connection == null)
            {
                _logger.LogInformation($"MediatX: Creating RabbitMQ Conection to '{_options.HostName}'...");
                var factory = new ConnectionFactory
                {
                    HostName = _options.HostName,
                    UserName = _options.Username,
                    Password = _options.Password,
                    VirtualHost = _options.VirtualHost,
                    Port = _options.Port,
                    DispatchConsumersAsync = true,
                };

                _connection = factory.CreateConnection();
                _channel = _connection.CreateModel();

                _channel.ExchangeDeclare(Constants.MediatXFallbackExchangeName, "fanout");
                _channel.ExchangeDeclare(Constants.MediatXDeadLetterExchangeName, "fanout");
                _channel.ExchangeDeclare(Constants.MediatXExchangeName, ExchangeType.Topic, arguments: new Dictionary<string, object>()
                {
                    { "alternate-exchange", Constants.MediatXFallbackExchangeName }
                });

                _channel.QueueDeclare(Constants.MediatXFallbackQueueName, true, false, false, new Dictionary<string, object>()
                {
                    { "x-max-length", 100000},
                    { "x-message-ttl", 1000*3600*24 }
                });
                _channel.QueueDeclare(Constants.MediatXDeadLetterQueueName, true, false, false, null);
                _channel.QueueBind(Constants.MediatXFallbackQueueName, Constants.MediatXFallbackExchangeName, "");
                _channel.QueueBind(Constants.MediatXDeadLetterQueueName, Constants.MediatXDeadLetterExchangeName, "");

                _logger.LogInformation("MediatX: ready !");
            }

            foreach (var (handler, eventTypes) in _options.EventHandlerTypes)
            {
                var queueName = $"{handler.TypeQueueName()}";
                _channel.QueueDeclare(queue: queueName, durable: _options.Durable, exclusive: false, autoDelete: _options.AutoDelete, arguments: new Dictionary<string, object>()
                {
                    { "x-dead-letter-exchange", Constants.MediatXDeadLetterExchangeName },
                    { "x-message-ttl", 1000*3600*24 }
                });
                var subscribers = new Dictionary<string, Func<ReadOnlyMemory<byte>, Task>>();
                foreach (var eventType in eventTypes)
                {
                    var routeKey = eventType.TypeRoutingKey();
                    _channel.QueueBind(queueName, Constants.MediatXExchangeName, routeKey);
                    subscribers.Add(routeKey, Bind(handler, eventType));
                }

                var consumer = new AsyncEventingBasicConsumer(_channel);

                consumer.Received += async (s, ea) =>
                 {
                     try
                     {
                         _logger.LogInformation("Message consumed, [{path}]: {messageType}", $"{Constants.MediatXExchangeName}/{ea.RoutingKey}", JsonSerializer.Serialize(new { ea.DeliveryTag, ea.Exchange, ea.RoutingKey, ea.BasicProperties }));
                         await subscribers[ea.RoutingKey](ea.Body);
                         _channel.BasicAck(ea.DeliveryTag, false);
                     }
                     catch (Exception e)
                     {
                         _logger.LogError(e, "Message consume failed at [{path}] for {message}: {messageType}", $"{Constants.MediatXExchangeName}/{ea.RoutingKey}", e.Message, JsonSerializer.Serialize(new { ea.DeliveryTag, ea.Exchange, ea.RoutingKey, ea.BasicProperties, Body = Encoding.UTF8.GetString(ea.Body.Span) }));
                         if (ea.BasicProperties.Headers?.TryGetValue("x-death", out var death) == true && (death as dynamic)?.count > 3)
                         {
                             _channel.BasicNack(ea.DeliveryTag, false, false);
                         }
                         else
                         {
                             _channel.BasicNack(ea.DeliveryTag, false, true);
                         }
                     }
                 };
                _channel.BasicConsume(queue: queueName, autoAck: false, consumer: consumer);
            }

            _channel.BasicQos(0, 1, false);
            return Task.CompletedTask;
        }

        private Func<ReadOnlyMemory<byte>, Task> Bind(Type handlerType, Type eventType)
        {
            var serviceType = typeof(IEventHandler<>).MakeGenericType(eventType);
            var notificationType = typeof(MediatR.INotificationHandler<>).MakeGenericType(eventType);
            var handle = notificationType.GetMethod(nameof(IEventHandler<IEvent>.Handle));
            // Each subscription owns its successful deliveries. Other subscribers and retries still need the payload.
            var completed = _options.DeDuplicationEnabled && _options.DeDuplicationTTL > 0
                ? new ConcurrentDictionary<string, byte>()
                : null;

            return async body =>
            {
                var hash = completed == null ? null : Convert.ToHexString(SHA256.HashData(body.Span));
                if (hash != null && completed.ContainsKey(hash))
                    return;

                var message = JsonSerializer.Deserialize(body.Span, eventType, _options.SerializerSettings)
                    ?? throw new JsonException($"Missing event body for {eventType}.");
                await using (var scope = _provider.CreateAsyncScope())
                {
                    var services = scope.ServiceProvider;
                    // Standalone subscribers can register IEventHandler<T>. Geex modules use MediatR's assembly scan.
                    var target = services.GetService(handlerType)
                        ?? services.GetServices(serviceType).FirstOrDefault(handlerType.IsInstanceOfType)
                        ?? services.GetServices(notificationType).FirstOrDefault(handlerType.IsInstanceOfType)
                        ?? throw new InvalidOperationException($"Missing subscription {handlerType} for {eventType}.");
                    await (Task)handle.InvokeFast(target, message, CancellationToken.None);
                }

                if (hash != null && completed.TryAdd(hash, 0))
                    _ = ExpireAsync(hash);
            };

            async Task ExpireAsync(string hash)
            {
                await Task.Delay(_options.DeDuplicationTTL);
                completed.TryRemove(hash, out _);
            }
        }

        /// <summary>
        /// Stops the asynchronous operation and closes the channel and connection.
        /// </summary>
        /// <param name="cancellationToken">A <see cref="CancellationToken"/> used to cancel the operation.</param>
        /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        public Task StopAsync(CancellationToken cancellationToken)
        {
            try
            {
                _channel?.Close();
            }
            catch
            {
            }

            try
            {
                _connection?.Close();
            }
            catch
            {
            }

            return Task.CompletedTask;
        }
    }
}
