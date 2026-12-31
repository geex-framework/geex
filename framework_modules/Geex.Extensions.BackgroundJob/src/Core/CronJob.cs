using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Cronos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Geex.Extensions.BackgroundJob.Core;

public abstract class CronJob<TImplementation> : BackgroundService where TImplementation : class, IHostedService
{
    private readonly ILogger<TImplementation> _logger;
    private readonly IServiceProvider _serviceProvider;
    private int _running;

    public abstract bool IsConcurrentAllowed { get; }
    public bool IsBusy => Volatile.Read(ref _running) != 0;
    public CronExpression Cron { get; }
    public TimeZoneInfo ScheduleTimeZone { get; }

    public static void Register(IServiceCollection services, string cron) =>
        services.AddHostedService<TImplementation>(sp => ActivatorUtilities.CreateInstance<TImplementation>(sp, cron));

    public CronJob(IServiceProvider sp, string cronExp) : this(sp, cronExp, TimeZoneInfo.Local) { }

    protected CronJob(IServiceProvider sp, string cronExp, TimeZoneInfo timeZone)
    {
        _serviceProvider = sp;
        _logger = sp.GetRequiredService<ILogger<TImplementation>>();
        ScheduleTimeZone = timeZone;
        var fields = cronExp.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        Cron = CronExpression.Parse(cronExp, fields == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var running = new List<Task>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var next = Cron.GetNextOccurrence(DateTimeOffset.UtcNow, ScheduleTimeZone);
                if (next is null) return;
                _logger.LogInformation("Job scheduled: [{JobName}], next execution will be at {Next}",
                    typeof(TImplementation).Name, next.Value);
                // 年度计划的间隔可能超过 Task.Delay 的上限.
                while (next.Value > DateTimeOffset.UtcNow)
                {
                    var remaining = next.Value - DateTimeOffset.UtcNow;
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 1, TimeSpan.FromDays(1).TotalMilliseconds)), stoppingToken);
                }
                stoppingToken.ThrowIfCancellationRequested();
                if (!IsConcurrentAllowed)
                {
                    await DoWork(stoppingToken);
                    continue;
                }

                for (var i = running.Count - 1; i >= 0; i--)
                {
                    if (!running[i].IsCompleted) continue;
                    await running[i];
                    running.RemoveAt(i);
                }
                running.Add(Task.Run(() => DoWork(stoppingToken), stoppingToken));
            }
        }
        finally
        {
            await Task.WhenAll(running);
        }
    }

    public virtual Task Run(IServiceProvider serviceProvider, CancellationToken cancellationToken) => Task.CompletedTask;

    public virtual async Task DoWork(CancellationToken cancellationToken)
    {
        if (IsConcurrentAllowed)
            Interlocked.Increment(ref _running);
        else if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            _logger.LogWarning("Job is busy: [{JobName}], skipping execution", typeof(TImplementation).Name);
            return;
        }

        try
        {
            _logger.LogInformation("Job processing: [{JobName}]", typeof(TImplementation).Name);
            await Run(_serviceProvider, cancellationToken);
            _logger.LogInformation("Job processed: [{JobName}]", typeof(TImplementation).Name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            _logger.LogError(error, "Job failed: [{JobName}]", typeof(TImplementation).Name);
            await OnException(error);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    protected virtual Task OnException(Exception exception) => Task.CompletedTask;
}
