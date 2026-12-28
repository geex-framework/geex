using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Geex.Common;

using MediatR;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MediatX
{
    /// <summary>
    /// Represents an mediatx that handles message routing and dispatching.
    /// </summary>
    public class Mediator : MediatR.Mediator, IMediator
    {
        private readonly IExternalMessageDispatcher _messageDispatcher;
        private readonly ILogger<Mediator> _logger;
        private static readonly AsyncLocal<bool> _requireEventSuccess = new();

        public Mediator(IServiceProvider serviceProvider, ILogger<Mediator> logger, bool enableDistributedEvent = false) : base(serviceProvider)
        {
            if (enableDistributedEvent)
            {
                this._messageDispatcher = serviceProvider.GetService<IExternalMessageDispatcher>();
            }
            this._logger = logger;
        }

        /// <summary>
        /// Sends a distributed event.
        /// </summary>
        /// <typeparam name="TEvent">The type of the event.</typeparam>
        /// <param name="event">The event request to send.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        public async Task PublishDistributedEvent<TEvent>(TEvent @event) where TEvent : IDistributedEvent
        {
            if (_messageDispatcher == default)
            {
                throw new InvalidOperationException("Distributed event handling is not enabled. Please configure GeexCoreModuleOptions.RabbitMq to enable it.");
            }
            var routingKey = @event.GetType().TypeRoutingKey();
            _logger.LogDebug("PublishDistributedEvent [{routingKey}] started.", routingKey);
            await _messageDispatcher.Notify(routingKey, @event);
            _logger.LogDebug("PublishDistributedEvent [{routingKey}] finished.", routingKey);
        }

        public async Task PublishRequired(IEvent @event, CancellationToken cancellationToken = default)
        {
            var previous = _requireEventSuccess.Value;
            _requireEventSuccess.Value = true;
            try
            {
                await base.Publish(@event, cancellationToken);
            }
            finally
            {
                _requireEventSuccess.Value = previous;
            }
        }

        /// <summary>
        /// Publishes the given notification by invoking the registered notification handlers.
        /// </summary>
        /// <param name="handlerExecutors">The notification handler executors.</param>
        /// <param name="event">The notification to publish.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        protected override async Task PublishCore(IEnumerable<NotificationHandlerExecutor> handlerExecutors, MediatR.INotification @event,
          CancellationToken cancellationToken)
        {
            try
            {
                if (@event is IDistributedEvent distributedEvent)
                {
                    await PublishDistributedEvent(distributedEvent);
                }
                else
                {
                    var local = handlerExecutors.Where(x => x.HandlerInstance is not IDistributedEventHandler);
                    await base.PublishCore(local, @event, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, ex.Message);
                if (_requireEventSuccess.Value) throw;
            }
        }
    }
}
