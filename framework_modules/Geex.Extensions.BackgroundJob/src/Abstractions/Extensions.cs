using System;
using System.Collections.Generic;

using Geex.Extensions.BackgroundJob;
using Geex.Extensions.BackgroundJob.Core;

using Microsoft.Extensions.DependencyInjection;

// ReSharper disable once CheckNamespace
namespace Microsoft.Extensions.DependencyInjection
{
    public static class Microsoft_Extensions_DependencyInjection
    {
        /// <summary>
        /// 注册job, 如果不传入cron表达式则默认读取配置[BackgroundJobModuleOptions:JobConfigs:<Job名称>]
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="services"></param>
        /// <param name="cronExp"></param>
        /// <exception cref="Exception"></exception>
        public static void AddJob<T>(this IServiceCollection services, string? cronExp = default) where T : CronJob<T>
        {
            var jobName = typeof(T).Name;
            var backgroundJobModuleOptions = services.GetSingletonInstance<BackgroundJobModuleOptions>();
            if (!backgroundJobModuleOptions.CronEnabled)
            {
                return;
            }
            cronExp ??= backgroundJobModuleOptions.JobConfigs.GetValueOrDefault(jobName);
            if (cronExp.IsNullOrEmpty())
            {
                throw new Exception($"[{jobName}]未配置, 查找配置结点: [{nameof(BackgroundJobModuleOptions)}:{nameof(BackgroundJobModuleOptions.JobConfigs)}:{jobName}]");
            }

            CronJob<T>.Register(services, cronExp);
        }
    }
}

// ReSharper disable once CheckNamespace
namespace Geex
{
    public static class UowExtensions
    {
        public static void ScheduleFireAndForgetTask(this IUnitOfWork uow, IFireAndForgetTask task, bool afterSaveChange, TimeSpan delay = default)
        {
            var taskScheduler = uow.ServiceProvider.GetRequiredService<FireAndForgetTaskScheduler>();
            if (afterSaveChange)
            {
                uow.DbContext.AfterSave((typeof(FireAndForgetTaskScheduler), task.Id), () => taskScheduler.Schedule(task, delay));
            }
            else
            {
                _ = taskScheduler.Schedule(task, delay);
            }
        }
    }
}
