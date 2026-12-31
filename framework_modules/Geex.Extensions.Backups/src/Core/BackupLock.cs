using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using StackExchange.Redis.Extensions.Core.Abstractions;

namespace Geex.Extensions.Backups.Core;

internal sealed class BackupLock : IAsyncDisposable
{
    internal const string Key = "geex:backups:executions";
    private const string CancellationChannel = "geex:backups:cancel:";
    private readonly IDatabase _database;
    private readonly ILogger<BackupLock>? _logger;
    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _execution;
    private ChannelMessageQueue? _subscription;
    private bool _mayOwnLock;
    private int _disposed;

    private BackupLock(IDatabase database, CancellationToken token, ILogger<BackupLock>? logger)
    {
        _database = database;
        _logger = logger;
        _execution = CancellationTokenSource.CreateLinkedTokenSource(token);
    }

    internal CancellationToken Token => _execution.Token;

    internal static async Task<BackupLock?> AcquireAsync(IServiceProvider services, CancellationToken token, bool force = false)
    {
        token.ThrowIfCancellationRequested();
        var database = services.GetRequiredService<IRedisDatabase>().Database;
        var execution = new BackupLock(database, token, services.GetService<ILogger<BackupLock>>());
        try
        {
            execution._subscription = await database.Multiplexer.GetSubscriber()
                .SubscribeAsync(RedisChannel.Literal(CancellationChannel + execution._id));
            execution._subscription.OnMessage(_ =>
            {
                try { execution._execution.Cancel(); }
                catch (ObjectDisposedException) { }
            });
            execution.Token.ThrowIfCancellationRequested();
            // A lost SET/GETSET reply can still leave this token in Redis.
            execution._mayOwnLock = true;
            if (force)
            {
                var previous = await database.StringGetSetAsync(Key, execution._id);
                if (previous.HasValue)
                {
                    try
                    {
                        await database.Multiplexer.GetSubscriber()
                            .PublishAsync(RedisChannel.Literal(CancellationChannel + previous), "cancel");
                    }
                    catch (Exception exception)
                    {
                        execution._logger?.LogWarning(exception,
                            "Could not request cancellation of the previous backup. The forced backup will continue.");
                    }
                }
            }
            else if (!await database.StringSetAsync(Key, execution._id, when: When.NotExists))
            {
                execution._mayOwnLock = false;
                await execution.DisposeAsync();
                return null;
            }
            execution.Token.ThrowIfCancellationRequested();
            return execution;
        }
        catch
        {
            await execution.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_mayOwnLock) await ReleaseAsync();
        try
        {
            if (_subscription != null) await _subscription.UnsubscribeAsync();
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "Could not unsubscribe from backup cancellation.");
        }
        finally { _execution.Dispose(); }
    }

    private async Task ReleaseAsync()
    {
        // Only the token-checked release is safe to replay after an ambiguous response.
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                await _database.LockReleaseAsync(Key, _id);
                return;
            }
            catch (Exception exception) when (attempt == 1 && exception is TimeoutException or RedisConnectionException)
            {
                _logger?.LogWarning(exception, "Retrying backup lock release.");
            }
            catch (Exception exception)
            {
                _logger?.LogError(exception,
                    "Could not confirm backup lock release. If ordinary backups remain blocked, check the active execution before forcing a new backup.");
                return;
            }
        }
    }
}
