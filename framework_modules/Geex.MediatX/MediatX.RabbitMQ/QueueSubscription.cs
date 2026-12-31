using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace MediatX.RabbitMQ;

internal sealed class QueueSubscription(
    IConnection connection,
    string queue,
    IReadOnlyDictionary<string, Func<ReadOnlyMemory<byte>, CancellationToken, Task>> routes,
    MessageDispatcherOptions options,
    ILogger logger,
    CancellationToken abort,
    Action<Action> schedule)
{
    private readonly object _settlement = new();
    private readonly SemaphoreSlim _delivery = new(1, 1);
    private volatile IModel _model;
    private volatile string _tag;
    private volatile bool _stopping;
    private int _generation;

    public void Prepare()
    {
        var model = connection.CreateModel();
        _model = model;
        model.QueueDeclare(queue, options.Durable, exclusive: false, autoDelete: options.AutoDelete,
            arguments: new Dictionary<string, object>
            {
                ["x-dead-letter-exchange"] = Constants.MediatXDeadLetterExchangeName,
                ["x-message-ttl"] = 1000 * 3600 * 24
            });
        foreach (var route in routes.Keys)
            model.QueueBind(queue, Constants.MediatXExchangeName, route);
        model.BasicQos(0, 1, false);
        model.ModelShutdown += (_, _) =>
        {
            // Automatic connection recovery can reuse the model with a new sequence of delivery tags.
            if (_stopping || model != _model) return;
            Interlocked.Increment(ref _generation);
            if (connection.IsOpen) schedule(() => Recover(model));
        };
    }

    public void Start()
    {
        var model = _model;
        var consumer = new SubscriptionConsumer(model, () =>
        {
            if (!_stopping && model == _model) schedule(() => Recover(model));
        });
        consumer.Received += (_, message) => ReceiveAsync(model, message);
        // A supplied tag is stable across automatic recovery and scoped to this consumer's channel.
        _tag = model.BasicConsume(queue, autoAck: false, consumerTag: queue, consumer: consumer);
    }

    // ConsumerCancelled also fires for a delayed shutdown of the channel that was already recovered.
    private sealed class SubscriptionConsumer(IModel model, Action onBrokerCancel) : AsyncEventingBasicConsumer(model)
    {
        public override async Task HandleBasicCancel(string consumerTag)
        {
            await base.HandleBasicCancel(consumerTag);
            onBrokerCancel();
        }
    }

    private async Task ReceiveAsync(IModel model, BasicDeliverEventArgs message)
    {
        var generation = Volatile.Read(ref _generation);
        bool Current() => !abort.IsCancellationRequested && model == _model && model.IsOpen &&
            generation == Volatile.Read(ref _generation);

        await _delivery.WaitAsync();
        try
        {
            if (_stopping || !Current()) return;
            var success = false;
            Task handling = null;
            try
            {
                handling = routes[message.RoutingKey](message.Body, abort);
                await handling.WaitAsync(abort);
                success = true;
            }
            catch (OperationCanceledException) when (abort.IsCancellationRequested)
            {
                // A handler can ignore cancellation. The client waits for its callbacks before closing.
                if (handling != null) _ = ObserveLateCompletion(handling);
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Processing {Queue}/{Route} delivery {Tag} failed.", queue, message.RoutingKey, message.DeliveryTag);
            }

            lock (_settlement)
            {
                if (!Current()) return;
                if (success)
                    model.BasicAck(message.DeliveryTag, multiple: false);
                else
                    model.BasicNack(message.DeliveryTag, multiple: false, requeue: !ExceededDeathLimit(message.BasicProperties));
            }
        }
        catch (Exception ex)
        {
            // Delivery status is uncertain after a channel error. Never send a second settlement.
            logger.LogError(ex, "Settling {Queue}/{Route} delivery {Tag} failed.", queue, message.RoutingKey, message.DeliveryTag);
            if (!_stopping) schedule(() => Recover(model));
        }
        finally
        {
            _delivery.Release();
        }
    }

    private async Task ObserveLateCompletion(Task handling)
    {
        try
        {
            await handling;
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogWarning(error, "A handler on {Queue} failed after shutdown.", queue);
        }
    }

    private bool ExceededDeathLimit(IBasicProperties properties)
    {
        if (properties.Headers?.TryGetValue("x-death", out var header) != true || header is not IEnumerable<object> deaths)
            return false;

        return deaths.OfType<IDictionary<string, object>>().Any(death =>
            death.TryGetValue("queue", out var source) && source is byte[] bytes && Encoding.UTF8.GetString(bytes) == queue &&
            death.TryGetValue("count", out var count) && count is long times && times > 3);
    }

    public void CheckConsumer()
    {
        var model = _model;
        lock (_settlement)
        {
            if (_stopping || abort.IsCancellationRequested) return;
            try
            {
                if (model is { IsOpen: true } && model.ConsumerCount(queue) > 0) return;
            }
            catch (global::RabbitMQ.Client.Exceptions.OperationInterruptedException) when (!model.IsOpen)
            {
                // A missing queue closes the channel. Recreate it with its original bindings.
            }
        }
        Recover(model);
    }

    private void Recover(IModel failed)
    {
        lock (_settlement)
        {
            if (_stopping || abort.IsCancellationRequested || _model != failed) return;
            _model = null;
        }
        if (failed is { IsOpen: true }) failed.Abort();
        failed?.Dispose();
        if (_stopping || abort.IsCancellationRequested) return;
        Prepare();
        Start();
        logger.LogInformation("Resumed subscription {Queue}.", queue);
    }

    public void Cancel()
    {
        _stopping = true;
        lock (_settlement)
        {
            if (_model is { IsOpen: true } && _tag != null) _model.BasicCancelNoWait(_tag);
        }
    }

    public async Task DrainAsync(CancellationToken cancellationToken)
    {
        await _delivery.WaitAsync(cancellationToken);
        _delivery.Release();
    }
}
