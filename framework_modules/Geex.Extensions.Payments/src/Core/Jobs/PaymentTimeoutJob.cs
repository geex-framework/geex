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
        using var scope = serviceProvider.CreateScope();
        var discovery = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var now = DateTimeOffset.UtcNow;
        // 只在发现待处理单号时跨租户. 渠道配置和状态推进必须使用原交易的租户和独立事务.
        List<(string Tenant, string ClientSn)> expired;
        using (discovery.As<GeexDbContext>().DisableAllDataFilters())
            expired = discovery.Query<Payment>()
                .Where(x => (x.Status == PaymentStatusEnum.Pending || x.Status == PaymentStatusEnum.Paying)
                    && x.ExpireAt <= now)
                .Select(x => new { x.TenantCode, x.ClientSn })
                .AsEnumerable()
                .Select(x => (x.TenantCode, x.ClientSn)).ToList();

        foreach (var (tenant, clientSn) in expired)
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
    }
}
