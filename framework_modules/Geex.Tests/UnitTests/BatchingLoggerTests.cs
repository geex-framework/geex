using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json.Nodes;
using Elasticsearch.Net;
using Geex.Extensions.Logging;
using Geex.Extensions.Logging.Commom;
using Geex.Extensions.Logging.Elasticsearch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Geex.Tests.UnitTests;

public class BatchingLoggerTests
{
    [Fact]
    public async Task Write_failure_is_visible_and_the_next_batch_still_drains()
    {
        using var metrics = new LogMetrics();
        var wrote = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var logger = new ProbeProvider(new Monitor<BatchingLoggerOptions>(new()
        {
            BatchSize = 1,
            FlushPeriod = TimeSpan.FromMilliseconds(10)
        }), (batch, _) =>
        {
            string message = batch.Single().Message;
            if (message == "fail") throw new IOException("unavailable");
            wrote.SetResult(message);
            return Task.CompletedTask;
        });

        logger.AddMessage(DateTimeOffset.Now, "fail");
        logger.AddMessage(DateTimeOffset.Now, "next");
        Assert.Equal("next", await wrote.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        logger.Dispose();
        Assert.Equal(1, metrics.Sum("geex.logging.write.errors", nameof(ProbeProvider)));
        Assert.Equal(1, metrics.Sum("geex.logging.dropped", nameof(ProbeProvider)));
    }

    [Fact]
    public void Logging_while_disabled_never_writes_synchronously_and_disposal_flushes_the_last_batch()
    {
        var monitor = new Monitor<BatchingLoggerOptions>(new() { IsEnabled = false });
        var saved = new ConcurrentQueue<string>();
        using var logger = new ProbeProvider(monitor, (batch, _) =>
        {
            foreach (var message in batch) saved.Enqueue(message.Message);
            return Task.CompletedTask;
        });
        logger.AddMessage(DateTimeOffset.Now, "disabled");
        monitor.Set(new() { IsEnabled = true });
        logger.AddMessage(DateTimeOffset.Now, "first");
        monitor.Set(new() { IsEnabled = false });
        logger.AddMessage(DateTimeOffset.Now, "ignored");
        monitor.Set(new() { IsEnabled = true });
        logger.AddMessage(DateTimeOffset.Now, "last");
        logger.Dispose();
        Assert.Equal(["first", "last"], saved.ToArray());
    }

    [Fact]
    public void File_size_rejection_does_not_discard_another_period_in_the_batch()
    {
        using var metrics = new LogMetrics();
        var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "geex-logs-" + Guid.NewGuid().ToString("N")));
        try
        {
            var first = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
            var path = Path.Combine(directory.FullName, "logs-20261216.log");
            File.WriteAllText(path, "full");
            using var file = new RollingFileLoggerProvider(new Monitor<RollingFileLoggerOptions>(new()
            {
                LogDirectory = directory.FullName, FileSizeLimit = 4
            }));
            file.AddMessage(first, "x");
            file.AddMessage(first.AddDays(1), "next");
            file.Dispose();
            Assert.Equal("full", File.ReadAllText(path));
            Assert.Equal("next", File.ReadAllText(Path.Combine(directory.FullName, "logs-20261217.log")));
            Assert.Equal(1, metrics.Sum("geex.logging.dropped", nameof(RollingFileLoggerProvider)));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public void Elasticsearch_template_registration_requires_explicit_opt_in()
    {
        using var host = new HostBuilder().Build();
        foreach (var enabled in new bool?[] { null, false, true })
        {
            var requests = new ConcurrentQueue<string>();
            var options = new EsLoggerOptions
            {
                TemplateName = "reviewed-template",
                OverwriteTemplate = true,
                Connection = new InMemoryConnection(Encoding.UTF8.GetBytes(
                    """{"acknowledged":true,"errors":false,"items":[{"index":{"status":201}}]}""")),
                ModifyConnectionSettings = config => config.OnRequestCompleted(call => requests.Enqueue(call.Uri.AbsolutePath))
            };
            if (enabled.HasValue) options.AutoRegisterTemplate = enabled.Value;
            using (var provider = new EsLoggerProvider(new Monitor<EsLoggerOptions>(options), host.Services.GetRequiredService<IHostEnvironment>()))
                provider.CreateLogger("test").LogInformation("template configuration");

            Assert.Equal(enabled == true, options.AutoRegisterTemplate);
            Assert.Equal(enabled == true ? 1 : 0, requests.Count(path => path.Contains("_template/reviewed-template")));
            Assert.Single(requests, path => path.Contains("_bulk"));
        }
    }

    [Fact]
    public void Elasticsearch_tracks_only_rejected_items_and_keeps_the_trace_id()
    {
        using var metrics = new LogMetrics();
        using var activity = new Activity("logging").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var host = new HostBuilder().Build();
        var failed = new ConcurrentQueue<LogMessage>();
        const string response = """{"errors":true,"items":[{"index":{"status":201}},{"index":{"status":429,"error":{"type":"busy"}}}]}""";
        var options = new EsLoggerOptions
        {
            Connection = new InMemoryConnection(Encoding.UTF8.GetBytes(response)),
            FailureCallback = failed.Enqueue
        };
        using var provider = new EsLoggerProvider(options, host.Services.GetRequiredService<IHostEnvironment>());
        var logger = provider.CreateLogger("test");
        logger.LogInformation("accepted");
        logger.LogInformation("rejected");
        provider.Dispose();

        var row = JsonNode.Parse(Assert.Single(failed).Message)!;
        Assert.Equal("rejected", row["message"]!.GetValue<string>());
        Assert.Equal(activity.TraceId.ToString(), row["traceId"]!.GetValue<string>());
        Assert.Equal(1, metrics.Sum("geex.logging.write.errors", nameof(EsLoggerProvider)));
        Assert.Equal(1, metrics.Sum("geex.logging.dropped", nameof(EsLoggerProvider)));
    }

    [Fact]
    public async Task A_full_queue_counts_the_rejected_message_and_reports_all_outstanding_work()
    {
        using var metrics = new LogMetrics();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new ConcurrentQueue<string>();
        using var provider = new ProbeProvider(new Monitor<BatchingLoggerOptions>(new()
        {
            BatchSize = 1,
            BackgroundQueueSize = 1
        }), async (batch, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            saved.Enqueue(batch.Single().Message);
        });
        provider.AddMessage(DateTimeOffset.Now, "inflight");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            provider.AddMessage(DateTimeOffset.Now, "queued");
            provider.AddMessage(DateTimeOffset.Now, "rejected");
            Assert.Equal(2, metrics.Backlog(nameof(ProbeProvider)));
            Assert.Equal(1, metrics.Sum("geex.logging.dropped", nameof(ProbeProvider)));
        }
        finally
        {
            release.SetResult();
        }
        provider.Dispose();
        Assert.Equal(["inflight", "queued"], saved.ToArray());
        Assert.Equal(0, metrics.Sum("geex.logging.write.errors", nameof(ProbeProvider)));
    }

    [Fact]
    public async Task Shutdown_cancels_a_blocked_writer_and_reports_unconfirmed_messages_once()
    {
        using var metrics = new LogMetrics();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var provider = new ProbeProvider(new Monitor<BatchingLoggerOptions>(new()
        {
            BatchSize = 1,
            ShutdownTimeout = TimeSpan.FromMilliseconds(100)
        }), async (_, token) =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { cancelled.TrySetResult(); }
        });
        provider.AddMessage(DateTimeOffset.Now, "writing");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        provider.AddMessage(DateTimeOffset.Now, "waiting");
        await Task.Run(provider.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        provider.Dispose();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, metrics.Sum("geex.logging.dropped", nameof(ProbeProvider)));
        Assert.Equal(1, metrics.Sum("geex.logging.write.errors", nameof(ProbeProvider)));
    }

    [Fact]
    public void The_registered_file_sink_binds_configuration_and_preserves_the_request_trace()
    {
        var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "geex-logs-" + Guid.NewGuid().ToString("N")));
        try
        {
            using var activity = new Activity("file-log").SetIdFormat(ActivityIdFormat.W3C).Start();
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Logging:RollingFile:LogDirectory"] = directory.FullName,
                ["Logging:RollingFile:FileName"] = "configured-"
            }).Build();
            using (var factory = LoggerFactory.Create(builder => builder
                .AddConfiguration(config.GetSection("Logging"))
                .AddRollingFile().AddRollingFile()))
            {
                factory.CreateLogger("test").LogInformation("event password=sentinel, Authorization: Local {Value}", "sentinel-token");
            }
            var file = Assert.Single(directory.GetFiles("configured-*.log"));
            var row = Assert.Single(File.ReadAllLines(file.FullName));
            Assert.Contains($"traceId={activity.TraceId}", row);
            Assert.Contains("event", row);
            Assert.DoesNotContain("sentinel", row);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(PeriodicityOptions.Monthly, "202601", "202602")]
    [InlineData(PeriodicityOptions.Daily, "20260101", "20260201")]
    [InlineData(PeriodicityOptions.Hourly, "2026010100", "2026020100")]
    [InlineData(PeriodicityOptions.Minutely, "202601010000", "202602010000")]
    public void Retention_only_removes_older_files_written_by_the_configured_period(
        PeriodicityOptions period, string oldStamp, string latestStamp)
    {
        var directory = Directory.CreateTempSubdirectory("geex-log-retention-");
        try
        {
            var otherPeriod = period == PeriodicityOptions.Hourly ? "20240229" : "2024022900";
            string[] unrelated = [$"app-{oldStamp}.csv", "app-20230229.log", $"app-{otherPeriod}.log", "app-archive.log", $"app-{oldStamp}.log.bak"];
            foreach (var name in unrelated)
                File.WriteAllText(Path.Combine(directory.FullName, name), "other");
            using (var file = new RollingFileLoggerProvider(new Monitor<RollingFileLoggerOptions>(new()
            {
                FileName = "app-", LogDirectory = directory.FullName, Periodicity = period, RetainedFileCountLimit = 1
            })))
            {
                var first = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                file.AddMessage(first, "old");
                file.AddMessage(first.AddMonths(1), "new");
            }
            Assert.False(File.Exists(Path.Combine(directory.FullName, $"app-{oldStamp}.log")));
            Assert.Equal("new", File.ReadAllText(Path.Combine(directory.FullName, $"app-{latestStamp}.log")));
            foreach (var name in unrelated)
                Assert.Equal("other", File.ReadAllText(Path.Combine(directory.FullName, name)));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task File_write_failure_is_counted_and_a_later_write_recovers()
    {
        using var metrics = new LogMetrics();
        var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "geex-logs-" + Guid.NewGuid().ToString("N")));
        try
        {
            var first = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
            var path = Path.Combine(directory.FullName, "logs-20261216.log");
            var reported = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var file = new RollingFileLoggerProvider(new Monitor<RollingFileLoggerOptions>(new()
            {
                BatchSize = 1, LogDirectory = directory.FullName, FailureCallback = message => reported.TrySetResult(message.Message)
            }));
            using (File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                file.AddMessage(first, "failed");
                Assert.Equal("failed", await reported.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            }
            file.AddMessage(first, "recovered");
            file.Dispose();
            Assert.Equal("recovered", File.ReadAllText(path));
            Assert.Equal(1, metrics.Sum("geex.logging.dropped", nameof(RollingFileLoggerProvider)));
            Assert.Equal(1, metrics.Sum("geex.logging.write.errors", nameof(RollingFileLoggerProvider)));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(503, """{"error":"unavailable"}""")]
    [InlineData(200, """{"errors":false,"items":[]}""")]
    public void Elasticsearch_unconfirmed_batch_reports_every_item_even_when_a_callback_fails(int status, string response)
    {
        using var metrics = new LogMetrics();
        using var host = new HostBuilder().Build();
        var failed = new ConcurrentQueue<string>();
        var options = new EsLoggerOptions
        {
            Connection = new InMemoryConnection(Encoding.UTF8.GetBytes(response), status),
            FailureCallback = message =>
            {
                failed.Enqueue(message.Message);
                if (failed.Count == 1) throw new IOException("callback failed");
            }
        };
        using var provider = new EsLoggerProvider(options, host.Services.GetRequiredService<IHostEnvironment>());
        provider.AddMessage(DateTimeOffset.Now, """{"message":1}""");
        provider.AddMessage(DateTimeOffset.Now, """{"message":2}""");
        provider.Dispose();
        Assert.Equal(["""{"message":1}""", """{"message":2}"""], failed.ToArray());
        Assert.Equal(2, metrics.Sum("geex.logging.write.errors", nameof(EsLoggerProvider)));
        Assert.Equal(2, metrics.Sum("geex.logging.dropped", nameof(EsLoggerProvider)));
    }

    [Fact]
    public async Task Elasticsearch_shutdown_excludes_accepted_items_during_failure_callback()
    {
        using var metrics = new LogMetrics();
        using var host = new HostBuilder().Build();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        const string response = """{"errors":true,"items":[{"index":{"status":201}},{"index":{"status":429}}]}""";
        using var provider = new EsLoggerProvider(new EsLoggerOptions
        {
            Connection = new InMemoryConnection(Encoding.UTF8.GetBytes(response)),
            BatchSize = 2, ShutdownTimeout = TimeSpan.FromMilliseconds(100),
            FailureCallback = _ =>
            {
                entered.SetResult();
                try { release.Wait(TimeSpan.FromSeconds(10)); }
                finally { finished.SetResult(); }
            }
        }, host.Services.GetRequiredService<IHostEnvironment>());
        var logger = provider.CreateLogger("test");
        logger.LogInformation("accepted");
        logger.LogInformation("rejected");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Run(provider.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, metrics.Sum("geex.logging.dropped", nameof(EsLoggerProvider)));
        }
        finally
        {
            release.Set();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task Shutdown_does_not_count_a_failed_write_twice_when_the_callback_is_blocked()
    {
        using var metrics = new LogMetrics();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var provider = new ProbeProvider(new Monitor<BatchingLoggerOptions>(new()
        {
            BatchSize = 1, ShutdownTimeout = TimeSpan.FromMilliseconds(100),
            FailureCallback = _ =>
            {
                entered.SetResult();
                try { Assert.True(release.Wait(TimeSpan.FromSeconds(10))); }
                finally { finished.SetResult(); }
            }
        }), (_, _) => throw new IOException("write failed"));
        provider.AddMessage(DateTimeOffset.Now, "rejected");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Run(provider.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, metrics.Sum("geex.logging.dropped", nameof(ProbeProvider)));
            Assert.Equal(2, metrics.Sum("geex.logging.write.errors", nameof(ProbeProvider)));
        }
        finally
        {
            release.Set();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void Elasticsearch_respects_provider_settings_and_programmatic_configuration_once()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Logging:Elasticsearch:IsEnabled"] = "false",
            ["Logging:Elasticsearch:BatchSize"] = "7",
        }).Build();
        using var host = new HostBuilder().ConfigureLogging(builder => builder
            .AddConfiguration(config.GetSection("Logging"))
            .AddElasticsearch(options => options.Connection = new InMemoryConnection())
            .AddElasticsearch()).Build();
        var logger = Assert.Single(host.Services.GetServices<ILoggerProvider>().OfType<EsLoggerProvider>());
        Assert.False(logger.IsEnabled);
        var options = host.Services.GetRequiredService<IOptionsMonitor<EsLoggerOptions>>().CurrentValue;
        Assert.Equal(7, options.BatchSize);
        Assert.IsType<InMemoryConnection>(options.Connection);
    }

    private sealed class ProbeProvider(IOptionsMonitor<BatchingLoggerOptions> options,
        Func<IEnumerable<LogMessage>, CancellationToken, Task> write) : BatchingLoggerProvider(options)
    {
        protected override Task WriteMessagesAsync(IEnumerable<LogMessage> messages, CancellationToken token) => write(messages, token);
    }

    private sealed class Monitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; private set; } = value;
        public T Get(string? name) => CurrentValue;
        private Action<T, string?>? _changed;
        public IDisposable? OnChange(Action<T, string?> listener)
        {
            _changed += listener;
            return null;
        }
        public void Set(T options)
        {
            CurrentValue = options;
            _changed?.Invoke(options, null);
        }
    }

    private sealed class LogMetrics : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<(string Instrument, string Provider, long Value)> _values = new();

        public LogMetrics()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == "Geex.Extensions.Logging")
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                foreach (var tag in tags)
                    if (tag.Key == "provider")
                        _values.Enqueue((instrument.Name, (string)tag.Value!, value));
            });
            _listener.Start();
        }

        public long Backlog(string provider)
        {
            _listener.RecordObservableInstruments();
            return _values.Last(item => item.Instrument == "geex.logging.backlog" && item.Provider == provider).Value;
        }

        public long Sum(string name, string provider) =>
            _values.Where(item => item.Instrument == name && item.Provider == provider).Sum(item => item.Value);
        public void Dispose() => _listener.Dispose();
    }
}
