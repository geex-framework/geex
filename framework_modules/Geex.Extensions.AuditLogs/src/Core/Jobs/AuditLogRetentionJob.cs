using System;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.AuditLogs.Core.Entities;
using Geex.Extensions.BackgroundJob.Core;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.AuditLogs.Core.Jobs;

public class AuditLogRetentionJob : CronJob<AuditLogRetentionJob>
{
    public AuditLogRetentionJob(IServiceProvider sp, string cronExp) : base(sp, cronExp)
    {
    }

    public override bool IsConcurrentAllowed => false;

    public override async Task Run(IServiceProvider serviceProvider, CancellationToken stoppingToken)
    {
        using var scope = serviceProvider.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var options = scope.ServiceProvider.GetRequiredService<AuditLogsModuleOptions>();
        using var _ = uow.As<GeexDbContext>().DisableAllDataFilters();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-options.RetentionDays);
        if (await uow.DeleteAsync<AuditLog>(x => x.CreatedOn < cutoff, stoppingToken) > 0)
            await uow.SaveChanges(stoppingToken);
    }
}
