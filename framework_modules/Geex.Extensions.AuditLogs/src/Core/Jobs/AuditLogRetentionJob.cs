using System;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.AuditLogs.Core.Entities;
using Geex.Extensions.BackgroundJob.Core;
using Geex.Notifications;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace Geex.Extensions.AuditLogs.Core.Jobs;

public class AuditLogRetentionJob : CronJob<AuditLogRetentionJob>
{
    public AuditLogRetentionJob(IServiceProvider sp, string cronExp) : base(sp, cronExp)
    {
    }

    public override bool IsConcurrentAllowed => false;

    public override async Task Run(IServiceProvider serviceProvider, CancellationToken stoppingToken)
    {
        const int batchSize = 512;
        var cutoff = DateTimeOffset.UtcNow.AddDays(-serviceProvider.GetRequiredService<AuditLogsModuleOptions>().RetentionDays);
        var expired = Builders<AuditLog>.Filter.Lt(x => x.CreatedOn, cutoff);
        while (true)
        {
            stoppingToken.ThrowIfCancellationRequested();
            using var scope = serviceProvider.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var db = uow.DbContext;
            var logs = db.Collection<AuditLog>();
            await using var transaction = db.SupportTransaction ? uow.StartExplicitTransaction() : null;

            // 保留期覆盖全部租户. 只读取本批 ID, 避免加载审计请求和响应正文.
            var ids = await logs.Find(db.Session, expired).SortBy(x => x.CreatedOn).Limit(batchSize)
                .Project(x => x.Id).ToListAsync(stoppingToken);
            if (ids.Count == 0) return;
            var batch = expired & Builders<AuditLog>.Filter.In(x => x.Id, ids);
            var deleted = await logs.DeleteManyAsync(db.Session, batch, cancellationToken: stoppingToken);
            if (deleted.DeletedCount != ids.Count)
                throw new InvalidOperationException("审计日志清理范围发生变化, 等待下次清理.");
            foreach (var id in ids) db.DomainEvents.Enqueue(new EntityDeletedEvent<AuditLog>(id));
            await uow.SaveChanges(stoppingToken);
            if (transaction != null) await uow.CommitExplicitTransaction();
            if (ids.Count < batchSize) return;
        }
    }
}
