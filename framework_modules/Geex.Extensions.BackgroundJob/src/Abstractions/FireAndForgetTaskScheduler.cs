using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Geex.Extensions.BackgroundJob;

public class FireAndForgetTaskScheduler(IServiceProvider rootServiceProvider)
{
    private readonly ILogger<FireAndForgetTaskScheduler>? _logger = rootServiceProvider.GetService<ILogger<FireAndForgetTaskScheduler>>();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();

    /// <summary>返回是否已受理任务. 同号任务退出后才可再次调度.</summary>
    public Task<bool> Schedule<TTask>(TTask task, TimeSpan delay = default) where TTask : IFireAndForgetTask
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        var id = task.Id;
        var cancellation = new CancellationTokenSource(TimeSpan.FromHours(1));
        if (!_running.TryAdd(id, cancellation))
        {
            cancellation.Dispose();
            _logger?.LogWarning("Task with ID {TaskId} is already scheduled and running.", id);
            return Task.FromResult(false);
        }

        // 即使在线程池开始执行前取消, 也需进入 finally 释放本次占用.
        _ = Task.Run(async () =>
        {
            try
            {
                var token = cancellation.Token;
                if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
                token.ThrowIfCancellationRequested();
                await using var scope = rootServiceProvider.CreateAsyncScope();
                task.ServiceProvider = scope.ServiceProvider;
                await task.Run(token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error)
            {
                _logger?.LogError(error, "Error executing fire-and-forget task {TaskId}", id);
            }
            finally
            {
                _running.TryRemove(id, out _);
                lock (cancellation) cancellation.Dispose();
            }
        });
        return Task.FromResult(true);
    }

    public void Cancel(string taskId)
    {
        if (!_running.TryGetValue(taskId, out var cancellation)) return;
        lock (cancellation)
        {
            if (_running.TryGetValue(taskId, out var current) && current == cancellation)
                cancellation.Cancel();
        }
    }
}
