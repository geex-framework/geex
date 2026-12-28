using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace MediatX.RabbitMQ;

/// <summary>Serializes messages independently and shares one publishing channel.</summary>
public class MessageDispatcher : IExternalMessageDispatcher, IDisposable
{
    private readonly MessageDispatcherOptions _options;
    private readonly ILogger<MessageDispatcher> _logger;
    private readonly IConnection _connection;
    private readonly IModel _sendChannel;
    private readonly Lock _publishing = new();
    private bool _disposed;

    /// <summary>Opens the publishing connection independently of the receiver.</summary>
    public MessageDispatcher(IOptions<MessageDispatcherOptions> options, ILogger<MessageDispatcher> logger = null)
    {
        _options = options.Value;
        _logger = logger ?? NullLogger<MessageDispatcher>.Instance;
        _connection = _options.CreateConnection();
        try
        {
            _sendChannel = _connection.CreateModel();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public async Task Notify<TEvent>(string routingKey, TEvent request, CancellationToken cancellationToken = default)
        where TEvent : IEvent
    {
        try
        {
            using var stream = new MemoryStream();
            await JsonSerializer.SerializeAsync(stream, request, request.GetType(), _options.SerializerSettings, cancellationToken);
            var body = stream.GetBuffer().AsMemory(0, (int)stream.Length);
            Publish(routingKey, body, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send distributed event on {Route}.", routingKey);
            throw;
        }
    }

    private void Publish(string routingKey, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        lock (_publishing)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            _sendChannel.BasicPublish(Constants.MediatXExchangeName, routingKey, mandatory: false, body: body);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_publishing)
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _sendChannel.Dispose();
            }
            finally
            {
                _connection.Dispose();
            }
        }
    }
}
