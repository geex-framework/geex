using Geex.Extensions.BackgroundJob.Core;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Core.Handlers;
using Geex.MultiTenant;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Geex.Extensions.Payments.Core.Jobs;

public class PaymentTimeoutJob(IServiceProvider sp, string cronExp) : CronJob<PaymentTimeoutJob>(sp, cronExp)
{
    public override bool IsConcurrentAllowed => false;

    public override async Task Run(IServiceProvider serviceProvider, CancellationToken stoppingToken)
    {
        var logger = serviceProvider.GetRequiredService<ILogger<PaymentTimeoutJob>>();
        var now = DateTimeOffset.UtcNow;
        const int batchSize = 200;
        string? after = null;
        while (true)
        {
            stoppingToken.ThrowIfCancellationRequested();
            List<Candidate> batch;
            // 跨租户范围只用于发现. 已处理记录可能退出结果集, 用稳定的主键继续读取.
            using (var scope = serviceProvider.CreateScope())
            {
                var discovery = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                using var filters = discovery.As<GeexDbContext>().DisableAllDataFilters();
                var query = discovery.Query<Payment>().AsNoTracking()
                    .Where(x => (x.Status == PaymentStatusEnum.Pending || x.Status == PaymentStatusEnum.Paying) && x.ExpireAt <= now);
                if (after != null) query = query.Where(x => string.CompareOrdinal(x.Id, after) > 0);
                batch = query.OrderBy(x => x.Id).Take(batchSize)
                    .Select(x => new Candidate(x.Id, x.TenantCode, x.ClientSn)).ToList();
            }

            foreach (var (_, tenant, clientSn) in batch)
            {
                stoppingToken.ThrowIfCancellationRequested();
                try
                {
                    using var paymentScope = serviceProvider.CreateScope();
                    var services = paymentScope.ServiceProvider;
                    using var current = services.GetRequiredService<ICurrentTenant>().Change(tenant);
                    var handler = services.GetRequiredService<PaymentHandler>();
                    await handler.ResolveExpired(clientSn, stoppingToken);
                    await handler.Uow.SaveChanges(stoppingToken);
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(error, "无法确认到期支付 {ClientSn} 的渠道结果, 请核实原交易.", clientSn);
                }
            }

            if (batch.Count < batchSize) return;
            after = batch[^1].Id;
        }
    }

    private sealed record Candidate(string Id, string? Tenant, string ClientSn);
}
