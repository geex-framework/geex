using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using RabbitMQ.Client;

namespace MediatX.RabbitMQ
{
    /// <summary>Hosts one receiver connection with an independent consumer per subscription.</summary>
    public class RequestsManager : BackgroundService
    {
        private readonly ILogger<RequestsManager> _logger;
        private readonly IServiceScopeFactory _scopes;
        private readonly MessageDispatcherOptions _options;
        private readonly SemaphoreSlim _lifetime = new(1, 1);
        private QueueSubscription[] _subscriptions = [];
        private Channel<Action> _repairs;
        private IConnection _connection;
        private CancellationTokenSource _abort;

        /// <summary>Resolves handlers in separate delivery scopes after the host starts.</summary>
        public RequestsManager(IOptions<MessageDispatcherOptions> options, ILogger<RequestsManager> logger, IServiceScopeFactory scopes)
        {
            _options = options.Value;
            _logger = logger;
            _scopes = scopes;
        }

        /// <inheritdoc />
        public override async Task StartAsync(CancellationToken cancellationToken)
        {
            await _lifetime.WaitAsync(cancellationToken);
            try
            {
                if (_connection != null) return;
                var connection = _connection = _options.CreateConnection();
                _abort = new CancellationTokenSource();
                var repairs = _repairs = Channel.CreateUnbounded<Action>(new() { SingleReader = true });
                DeclareTopology(connection.CreateModel());
                var subscriptions = _subscriptions = _options.EventHandlerTypes.Select(pair =>
                    new QueueSubscription(connection, pair.Key.TypeQueueName(),
                        pair.Value.ToDictionary(type => type.TypeRoutingKey(), type => Bind(pair.Key, type)),
                        _options, _logger, _abort.Token, action => repairs.Writer.TryWrite(action))).ToArray();

                if (connection is IAutorecoveringConnection recovering)
                {
                    recovering.ConnectionRecoveryError += (_, error) =>
                        _logger.LogError(error.Exception, "RabbitMQ receiver connection recovery failed.");
                    recovering.RecoverySucceeded += (_, _) =>
                    {
                        foreach (var subscription in subscriptions)
                            repairs.Writer.TryWrite(subscription.CheckConsumer);
                    };
                }

                // Bind every route before a handler can publish a follow-up event.
                foreach (var subscription in subscriptions)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    subscription.Prepare();
                }
                foreach (var subscription in subscriptions)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    subscription.Start();
                }
                cancellationToken.ThrowIfCancellationRequested();
                await base.StartAsync(cancellationToken);
                _logger.LogInformation("MediatX listening on {QueueCount} queues.", subscriptions.Length);
            }
            catch
            {
                Close(abort: true);
                throw;
            }
            finally
            {
                _lifetime.Release();
            }
        }

        private static void DeclareTopology(IModel channel)
        {
            channel.ExchangeDeclare(Constants.MediatXFallbackExchangeName, "fanout");
            channel.ExchangeDeclare(Constants.MediatXDeadLetterExchangeName, "fanout");
            channel.ExchangeDeclare(Constants.MediatXExchangeName, ExchangeType.Topic, arguments: new Dictionary<string, object>()
            {
                { "alternate-exchange", Constants.MediatXFallbackExchangeName }
            });

            channel.QueueDeclare(Constants.MediatXFallbackQueueName, true, false, false, new Dictionary<string, object>()
            {
                { "x-max-length", 100000},
                { "x-message-ttl", 1000*3600*24 }
            });
            channel.QueueDeclare(Constants.MediatXDeadLetterQueueName, true, false, false, null);
            channel.QueueBind(Constants.MediatXFallbackQueueName, Constants.MediatXFallbackExchangeName, "");
            channel.QueueBind(Constants.MediatXDeadLetterQueueName, Constants.MediatXDeadLetterExchangeName, "");
        }

        /// <inheritdoc />
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // A channel cannot close itself while its dispatch callback is running.
            var connection = _connection;
            await foreach (var repair in _repairs.Reader.ReadAllAsync(stoppingToken))
            {
                if (stoppingToken.IsCancellationRequested) return;
                if (!connection.IsOpen) continue;
                try
                {
                    repair();
                }
                catch (Exception error) when (!connection.IsOpen || stoppingToken.IsCancellationRequested)
                {
                    _logger.LogWarning(error, "RabbitMQ subscription repair interrupted.");
                }
            }
        }

        private Func<ReadOnlyMemory<byte>, CancellationToken, Task> Bind(Type handlerType, Type eventType)
        {
            var serviceType = typeof(IEventHandler<>).MakeGenericType(eventType);
            var notificationType = typeof(MediatR.INotificationHandler<>).MakeGenericType(eventType);
            var handle = MethodInvoker.Create(notificationType.GetMethod(nameof(IEventHandler<IEvent>.Handle))!);
            // Each subscription owns its successful deliveries. Other subscribers and retries still need the payload.
            var completed = _options.DeDuplicationEnabled && _options.DeDuplicationTTL > 0
                ? new ConcurrentDictionary<string, byte>()
                : null;

            return async (body, cancellationToken) =>
            {
                var hash = completed == null ? null : Convert.ToHexString(SHA256.HashData(body.Span));
                if (hash != null && completed.ContainsKey(hash))
                    return;

                var message = JsonSerializer.Deserialize(body.Span, eventType, _options.SerializerSettings)
                    ?? throw new JsonException($"Missing event body for {eventType}.");
                await using (var scope = _scopes.CreateAsyncScope())
                {
                    var services = scope.ServiceProvider;
                    // Standalone subscribers can register IEventHandler<T>. Geex modules use MediatR's assembly scan.
                    var target = services.GetService(handlerType)
                        ?? services.GetServices(serviceType).FirstOrDefault(handlerType.IsInstanceOfType)
                        ?? services.GetServices(notificationType).FirstOrDefault(handlerType.IsInstanceOfType)
                        ?? throw new InvalidOperationException($"Missing subscription {handlerType} for {eventType}.");
                    await (Task)handle.Invoke(target, message, cancellationToken);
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

        /// <inheritdoc />
        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            await _lifetime.WaitAsync(CancellationToken.None);
            var drained = false;
            try
            {
                if (_connection == null) return;
                await base.StopAsync(cancellationToken);
                foreach (var subscription in _subscriptions)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    subscription.Cancel();
                }
                await Task.WhenAll(_subscriptions.Select(subscription => subscription.DrainAsync(cancellationToken)));
                drained = true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Consumer drain timed out. Returning unsettled messages to RabbitMQ.");
            }
            finally
            {
                try { Close(abort: !drained); }
                finally { _lifetime.Release(); }
            }
        }

        private void Close(bool abort)
        {
            var connection = Interlocked.Exchange(ref _connection, null);
            if (connection == null) return;
            _repairs.Writer.TryComplete();
            _subscriptions = [];
            using (_abort)
            using (connection)
            {
                if (!abort && connection.IsOpen)
                {
                    connection.Close();
                    return;
                }
                try
                {
                    _abort.Cancel();
                }
                catch (AggregateException error)
                {
                    _logger.LogWarning(error, "Consumer cancellation failed.");
                }
                connection.Abort(TimeSpan.Zero);
            }
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            base.Dispose();
            Close(abort: true);
        }
    }
}
