using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Geex.Common;

using MediatR;
using MediatR.NotificationPublishers;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediatX
{
    /// <summary>Routes distributed events before MediatR resolves local notification handlers.</summary>
    public class Mediator : IMediator
    {
        private readonly MediatR.Mediator _local;
        private readonly IExternalMessageDispatcher _messageDispatcher;
        private readonly ILogger<Mediator> _logger;
        private static readonly AsyncLocal<bool> _requireEventSuccess = new();

        /// <summary>Binds the local pipeline and optional transport to the current service scope.</summary>
        public Mediator(IServiceProvider serviceProvider, ILogger<Mediator> logger, bool enableDistributedEvent = false)
        {
            _local = new MediatR.Mediator(serviceProvider, new LocalNotifications(this));
            if (enableDistributedEvent)
                _messageDispatcher = serviceProvider.GetService<IExternalMessageDispatcher>();
            _logger = logger ?? NullLogger<Mediator>.Instance;
        }

        /// <inheritdoc />
        public Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default)
            => _local.Send(request, cancellationToken);

        /// <inheritdoc />
        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : MediatR.IRequest
            => _local.Send(request, cancellationToken);

        /// <inheritdoc />
        public Task<object> Send(object request, CancellationToken cancellationToken = default)
            => _local.Send(request, cancellationToken);

        /// <inheritdoc />
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => _local.CreateStream(request, cancellationToken);

        /// <inheritdoc />
        public IAsyncEnumerable<object> CreateStream(object request, CancellationToken cancellationToken = default)
            => _local.CreateStream(request, cancellationToken);

        /// <inheritdoc />
        public Task Publish(object notification, CancellationToken cancellationToken = default)
            => notification is INotification message
                ? Publish(message, cancellationToken)
                : _local.Publish(notification, cancellationToken);

        /// <inheritdoc />
        public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : INotification
        {
            if (notification is not IDistributedEvent distributed)
                return _local.Publish(notification, cancellationToken);

            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);

            return Execute(distributed, () => Dispatch(distributed, cancellationToken));
        }

        /// <inheritdoc />
        public Task PublishDistributedEvent<TEvent>(TEvent @event) where TEvent : IDistributedEvent
            => Dispatch(@event, CancellationToken.None);

        private async Task Dispatch<TEvent>(TEvent message, CancellationToken cancellationToken) where TEvent : IDistributedEvent
        {
            if (_messageDispatcher == null)
                throw new InvalidOperationException("Distributed event handling is not enabled. Please configure GeexCoreModuleOptions.RabbitMq to enable it.");

            var routingKey = message.GetType().TypeRoutingKey();
            _logger.LogDebug("PublishDistributedEvent [{routingKey}] started.", routingKey);
            await _messageDispatcher.Notify(routingKey, message, cancellationToken);
            _logger.LogDebug("PublishDistributedEvent [{routingKey}] finished.", routingKey);
        }

        /// <inheritdoc />
        public async Task PublishRequired(IEvent @event, CancellationToken cancellationToken = default)
        {
            var previous = _requireEventSuccess.Value;
            _requireEventSuccess.Value = true;
            try
            {
                await Publish(@event, cancellationToken);
            }
            finally
            {
                _requireEventSuccess.Value = previous;
            }
        }

        // Keep native argument validation and local activation outside the ordinary event error policy.
        private async Task Execute(INotification message, Func<Task> publish)
        {
            try
            {
                await publish();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to publish event {EventType}.", message.GetType().FullName);
                if (_requireEventSuccess.Value) throw;
            }
        }

        private sealed class LocalNotifications(Mediator owner) : INotificationPublisher
        {
            private readonly ForeachAwaitPublisher _publisher = new();

            public Task Publish(IEnumerable<NotificationHandlerExecutor> handlerExecutors, INotification notification,
                CancellationToken cancellationToken)
            {
                var local = handlerExecutors.Where(x => x.HandlerInstance is not IDistributedEventHandler);
                return owner.Execute(notification, () => _publisher.Publish(local, notification, cancellationToken));
            }
        }
    }
}
