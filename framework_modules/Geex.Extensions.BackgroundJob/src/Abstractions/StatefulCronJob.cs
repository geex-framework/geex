using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.BackgroundJob.Core;
using Geex.Extensions.BackgroundJob.Gql.Types;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson.Serialization;

namespace Geex.Extensions.BackgroundJob;

public abstract class StatefulCronJob<TState, TImplementation> : CronJob<TImplementation>
    where TImplementation : class, IHostedService where TState : JobState, new()
{
    static StatefulCronJob()
    {
        BsonClassMap.LookupClassMap(typeof(TState)).Inherit<JobState>();
    }

    protected StatefulCronJob(IServiceProvider sp, string cronExp) : base(sp, cronExp) { }

    public override async Task Run(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.Now;
        try
        {
            await using var scope = serviceProvider.CreateAsyncScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var state = LoadState(work);
            await Run(scope.ServiceProvider, state, cancellationToken);
            await RecordExecution(work, state, started, null, cancellationToken);
        }
        catch (Exception error)
        {
            // 失败任务可能已修改跟踪的实体, 记录历史须使用全新的工作单元.
            try
            {
                await using var scope = serviceProvider.CreateAsyncScope();
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await RecordExecution(work, LoadState(work), started, error, CancellationToken.None);
            }
            catch (Exception historyError)
            {
                serviceProvider.GetService<ILogger<TImplementation>>()?.LogError(historyError,
                    "Failed to record execution of {JobName}.", GetType().Name);
            }
            throw;
        }
    }

    private TState LoadState(IUnitOfWork work)
    {
        var name = GetType().Name;
        return work.Query<TState>().FirstOrDefault(x => x.JobName == name)
            ?? work.Attach(new TState { JobName = name, Cron = Cron.ToString() });
    }

    private async Task RecordExecution(IUnitOfWork work, TState state, DateTimeOffset started,
        Exception? error, CancellationToken token)
    {
        var ended = DateTimeOffset.Now;
        state.Cron = Cron.ToString();
        state.LastExecutionTime = ended;
        state.NextExecutionTime = Cron.GetNextOccurrence(ended, ScheduleTimeZone);
        work.Attach(new JobExecutionHistory
        {
            JobName = state.JobName,
            JobGroup = GetType().Namespace,
            ExecutionStartTime = started,
            ExecutionEndTime = ended,
            IsSuccess = error == null,
            Message = error == null ? null : $"{error.GetType().Name}: {error.Message}"
        });
        await work.SaveChanges(token);
    }

    public abstract Task Run(IServiceProvider serviceProvider, TState jobState, CancellationToken cancellationToken);
}
