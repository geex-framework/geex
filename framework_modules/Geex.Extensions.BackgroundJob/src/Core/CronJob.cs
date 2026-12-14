using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;

using Cronos;

using EasyCronJob.Abstractions;
using Geex.Extensions.BackgroundJob.Gql.Types;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Entities;

namespace Geex.Extensions.BackgroundJob.Core
{
    public abstract class CronJob<TImplementation> : CronJobService where TImplementation : class, IHostedService
    {
        public abstract bool IsConcurrentAllowed { get; }
        public bool IsBusy { get; private set; }
        public static void Register(IServiceCollection services, string cron)
        {
            services.AddHostedService<TImplementation>(x => Activator.CreateInstance(typeof(TImplementation), new object[] { x, cron }).As<TImplementation>());
        }
        private readonly ILogger<CronJobService> _logger;

        /// <summary>
        /// note: service provider here is singleton root service provider
        /// </summary>
        /// <param name="sp"></param>
        /// <param name="cronExp"></param>
        public CronJob(IServiceProvider sp, string cronExp)
            : this(sp, cronExp, TimeZoneInfo.Local)
        {
        }

        protected CronJob(IServiceProvider sp, string cronExp, TimeZoneInfo timeZone)
            : base(cronExp, timeZone, cronExp.Trim().Count(x => x == ' ') == 5 ? CronFormat.IncludeSeconds : CronFormat.Standard)
        {
            ScheduleTimeZone = timeZone;
            this._logger = sp.GetService<ILogger<CronJobService>>();
            this.Cron = CronExpression.Parse(cronExp, cronExp.Trim().Count(x => x == ' ') == 5 ? CronFormat.IncludeSeconds : CronFormat.Standard);
            this.ServiceProvider = sp;
        }

        public CronExpression Cron { get; private set; }

        public TimeZoneInfo ScheduleTimeZone { get; }

        private IServiceProvider ServiceProvider { get; set; }

        private readonly object _timerGate = new();
        private System.Timers.Timer? _timer;

        /// <inheritdoc />
        protected override Task ScheduleJob(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.CompletedTask;
            }
            var now = DateTimeOffset.UtcNow;
            var next = this.Cron.GetNextOccurrence(now, ScheduleTimeZone);
            if (next is null)
            {
                return Task.CompletedTask;
            }
            // EasyCronJob 2.1.0 在边界秒会以非正间隔创建 System.Timers.Timer 并抛
            // ArgumentException 杀死进程；这里自行调度并保证间隔至少 1ms。
            var delay = next.Value - now;
            if (delay <= TimeSpan.Zero)
            {
                delay = TimeSpan.FromMilliseconds(1);
            }
            var interval = Math.Max(1d, delay.TotalMilliseconds);
            var timer = new System.Timers.Timer(interval) { AutoReset = false };
            timer.Elapsed += async (_, _) =>
            {
                timer.Dispose();
                lock (_timerGate)
                {
                    if (ReferenceEquals(_timer, timer)) _timer = null;
                }
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                await DoWork(cancellationToken);
                if (!cancellationToken.IsCancellationRequested)
                {
                    await ScheduleJob(cancellationToken);
                }
            };
            lock (_timerGate)
            {
                _timer?.Dispose();
                _timer = timer;
            }
            timer.Start();
            _logger.LogInformation("Job scheduled: [{JobName}], next execution will be at {next}", typeof(TImplementation).Name, next.Value.ToLocalTime());
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public override async Task StartAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Job starting: [{JobName}]", typeof(TImplementation).Name);
            try
            {
                await base.StartAsync(cancellationToken);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Job failed to start: [{JobName}]", typeof(TImplementation).Name);
            }
            _logger.LogInformation("Job started: [{JobName}]", typeof(TImplementation).Name);
        }

        /// <summary>
        /// 真正执行逻辑
        /// </summary>
        /// <param name="serviceProvider"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        public virtual Task Run(IServiceProvider serviceProvider, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public override async Task DoWork(CancellationToken cancellationToken)
        {

            if (IsBusy && !IsConcurrentAllowed)
            {
                _logger.LogWarning("Job is busy: [{JobName}], skipping execution", typeof(TImplementation).Name);
                return;
            }
            IsBusy = true;
            var startTime = DateTimeOffset.Now;
            try
            {
                _logger.LogInformation("Job processing: [{JobName}]", typeof(TImplementation).Name);
                await this.Run(this.ServiceProvider, cancellationToken);
                _logger.LogInformation("Job processed: [{JobName}]", typeof(TImplementation).Name);
                await RecordExecutionHistory(startTime, DateTimeOffset.Now, true, null);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Job failed: [{JobName}]", typeof(TImplementation).Name);
                // 库里只留一行摘要（类型: 消息，截断防爆），完整堆栈只进上方 LogError 日志——后台 job 设计预期即可能反复异常，避免堆栈写入放大
                await RecordExecutionHistory(startTime, DateTimeOffset.Now, false, Summarize(e));
                await this.OnException(e);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// 每个任务保留的执行历史条数，超出部分在写入后裁剪
        /// </summary>
        private const int MaxExecutionHistoryPerJob = 200;

        /// <summary>
        /// 统一执行记录：每次执行后写入 <see cref="JobExecutionHistory"/> 并按 JobName 裁剪。
        /// 记录与裁剪失败仅记日志，不向外抛出，不影响调度循环。
        /// </summary>
        private async Task RecordExecutionHistory(DateTimeOffset startTime, DateTimeOffset endTime, bool isSuccess, string? message)
        {
            try
            {
                using var scope = this.ServiceProvider.CreateScope();
                var uow = scope.ServiceProvider.GetService<IUnitOfWork>();
                if (uow is null)
                {
                    return;
                }
                var jobName = this.GetType().Name;
                uow.Attach(new JobExecutionHistory
                {
                    JobName = jobName,
                    JobGroup = typeof(TImplementation).Namespace,
                    ExecutionStartTime = startTime,
                    ExecutionEndTime = endTime,
                    IsSuccess = isSuccess,
                    Message = message,
                });
                await uow.SaveChanges(CancellationToken.None);
                await TrimExecutionHistories(uow, jobName);
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Job execution history failed to record: [{JobName}]", typeof(TImplementation).Name);
            }
        }

        /// <summary>
        /// 按 JobName 裁剪执行历史，仅保留最近 <see cref="MaxExecutionHistoryPerJob"/> 条。
        /// 以第 200 条（含）的执行开始时间为水位，删除更早的记录（同一水位时间的记录一并保留）。
        /// 注：查询提供程序的 Skip 语义不可靠，这里用 Take 取窗口后取末位水位；
        /// 删除走静态 DB 通道，避免存量大数据量首次裁剪时按 id 逐条堆积领域事件。
        /// </summary>
        private static async Task TrimExecutionHistories(IUnitOfWork uow, string jobName)
        {
            var recentStartTimes = uow.Query<JobExecutionHistory>()
                .Where(x => x.JobName == jobName)
                .OrderByDescending(x => x.ExecutionStartTime)
                .Take(MaxExecutionHistoryPerJob)
                .Select(x => x.ExecutionStartTime)
                .ToList();
            if (recentStartTimes.Count < MaxExecutionHistoryPerJob)
            {
                return;
            }
            var cutoff = recentStartTimes[recentStartTimes.Count - 1];
            await DB.DeleteAsync<JobExecutionHistory>(x => x.JobName == jobName && x.ExecutionStartTime < cutoff, cancellation: CancellationToken.None);
        }

        private static string Summarize(Exception exception)
        {
            var summary = $"{exception.GetType().Name}: {exception.Message}";
            const int maxLength = 500;
            return summary.Length > maxLength ? summary[..maxLength] : summary;
        }

        protected virtual Task OnException(Exception exception)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Job stopping: [{JobName}]", typeof(TImplementation).Name);
            try
            {
                lock (_timerGate)
                {
                    _timer?.Dispose();
                    _timer = null;
                }
                await base.StopAsync(cancellationToken);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Job failed to stop: [{JobName}]", typeof(TImplementation).Name);
            }
            _logger.LogInformation("Job stopped: [{JobName}]", typeof(TImplementation).Name);

        }
    }
}
