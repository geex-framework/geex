using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Geex.Extensions.Logging.Commom;

public abstract class BatchingLoggerProvider : ILoggerProvider
{
    private readonly Channel<LogMessage> _queue;
    private readonly Task _worker;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TimeSpan _shutdownTimeout;
    private readonly TimeSpan _flushPeriod;
    private readonly int _batchSize;
    private readonly IDisposable? _optionsChangeToken;
    private readonly Action<LogMessage>? _failureCallback;
    private readonly Meter _meter = new("Geex.Extensions.Logging");
    private readonly KeyValuePair<string, object?> _provider;
    private readonly Counter<long> _dropped;
    private readonly Counter<long> _errors;
    private long _pending;
    private int _resolvedInBatch;
    private volatile bool _enabled;
    private int _disposed;

    protected BatchingLoggerProvider(IOptionsMonitor<BatchingLoggerOptions> options) : this(options.CurrentValue)
    {
        _optionsChangeToken = options.OnChange(updated => _enabled = updated.IsEnabled);
    }

    protected BatchingLoggerProvider(BatchingLoggerOptions options)
    {
        _enabled = options.IsEnabled;
        _shutdownTimeout = options.ShutdownTimeout;
        _flushPeriod = options.FlushPeriod;
        _batchSize = options.BatchSize ?? int.MaxValue;
        _failureCallback = options.FailureCallback;
        _provider = new("provider", GetType().Name);
        _meter.CreateObservableGauge("geex.logging.backlog",
            () => new Measurement<long>(Interlocked.Read(ref _pending), _provider), "{message}");
        _dropped = _meter.CreateCounter<long>("geex.logging.dropped", "{message}");
        _errors = _meter.CreateCounter<long>("geex.logging.write.errors", "{error}");

        _queue = options.BackgroundQueueSize is int capacity
            ? Channel.CreateBounded<LogMessage>(new BoundedChannelOptions(capacity) { SingleReader = true })
            : Channel.CreateUnbounded<LogMessage>(new UnboundedChannelOptions { SingleReader = true });
        _worker = ProcessLogQueue(_shutdown.Token);
    }

    public bool IsEnabled => _enabled && Volatile.Read(ref _disposed) == 0;
    public virtual ILogger CreateLogger(string categoryName) => new BatchingLogger(this, categoryName);

    protected abstract Task WriteMessagesAsync(IEnumerable<LogMessage> messages, CancellationToken token);

    public void AddMessage(DateTimeOffset timestamp, string message)
    {
        if (!IsEnabled) return;
        Interlocked.Increment(ref _pending);
        if (!_queue.Writer.TryWrite(new LogMessage { Message = message, Timestamp = timestamp }))
        {
            Interlocked.Decrement(ref _pending);
            RecordDrop(1, IsEnabled ? "queue_full" : "shutdown");
        }
    }

    private async Task ProcessLogQueue(CancellationToken token)
    {
        var batch = new List<LogMessage>();
        var reader = _queue.Reader;
        while (!token.IsCancellationRequested && await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            await ReadBatchAsync(reader, batch).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;
            _resolvedInBatch = 0;
            try
            {
                await WriteMessagesAsync(batch, token).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                RecordWriteFailure(batch, "write", error);
            }
            Interlocked.Add(ref _pending, _resolvedInBatch - batch.Count);
            batch.Clear();
        }
    }

    private async Task ReadBatchAsync(ChannelReader<LogMessage> reader, List<LogMessage> batch)
    {
        using var window = new CancellationTokenSource(_flushPeriod);
        try
        {
            do
            {
                if (reader.TryRead(out var item)) batch.Add(item);
                if (batch.Count >= _batchSize || window.IsCancellationRequested) return;
            }
            while (await reader.WaitToReadAsync(window.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (window.IsCancellationRequested) { }
    }

    // Sending diagnostics through ILogger here would feed the failing provider again.
    protected void RecordError(string reason, Exception error) =>
        _errors.Add(1, _provider, new("reason", reason), new("error.type", error.GetType().Name));

    protected void RecordWriteFailure(IReadOnlyCollection<LogMessage> messages, string reason, Exception? error = null)
        => RecordWriteResult(messages.Count, messages, reason, error);

    private protected void RecordWriteResult(int resolved, IReadOnlyCollection<LogMessage> messages, string reason, Exception? error)
    {
        if (_shutdown.IsCancellationRequested) return;
        // 关闭超时按剩余未确认项计数. 同一响应中的成功项和拒绝项需在用户回调之前一起扣除.
        _resolvedInBatch += resolved;
        Interlocked.Add(ref _pending, -resolved);
        if (error != null) RecordError(reason, error);
        RecordDrop(messages.Count, reason);
        if (_failureCallback == null) return;
        foreach (var item in messages)
        {
            try { _failureCallback(item); }
            catch (Exception callbackError) { RecordError("callback", callbackError); }
        }
    }

    private void RecordDrop(long count, string reason) => _dropped.Add(count, _provider, new("reason", reason));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _optionsChangeToken?.Dispose();
        _queue.Writer.TryComplete();
        if (_worker.Wait(_shutdownTimeout)) _shutdown.Dispose();
        else
        {
            _ = CancelWriterAsync();
            var unconfirmed = Interlocked.Read(ref _pending);
            RecordError("shutdown", new TimeoutException());
            if (unconfirmed > 0) RecordDrop(unconfirmed, "shutdown");
        }
        _meter.Dispose();
    }

    private async Task CancelWriterAsync()
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);
        await _worker.ConfigureAwait(false);
        _shutdown.Dispose();
    }
}
