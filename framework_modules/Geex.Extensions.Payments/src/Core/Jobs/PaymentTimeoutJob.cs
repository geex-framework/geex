using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.BackgroundJob.Core;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Geex.Extensions.Payments.Core.Jobs;

public class PaymentTimeoutJob : CronJob<PaymentTimeoutJob>
{
    public PaymentTimeoutJob(IServiceProvider sp, string cronExp) : base(sp, cronExp)
    {
    }

    public override bool IsConcurrentAllowed => false;

    public override async Task Run(IServiceProvider serviceProvider, CancellationToken stoppingToken)
    {
        var logger = serviceProvider.GetRequiredService<ILogger<PaymentTimeoutJob>>();
        List<string> clientSns;
        using (var scope = serviceProvider.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var _ = uow.As<GeexDbContext>().DisableAllDataFilters();
            var now = DateTimeOffset.UtcNow;
            clientSns = uow.Query<Payment>()
                .Where(x => x.Status == PaymentStatusEnum.Pending || x.Status == PaymentStatusEnum.Paying)
                .ToList()
                .Where(x => x.ExpireAt != null && x.ExpireAt <= now)
                .Select(x => x.ClientSn)
                .ToList();
        }

        foreach (var clientSn in clientSns)
        {
            stoppingToken.ThrowIfCancellationRequested();
            try
            {
                using var scope = serviceProvider.CreateScope();
                await CloseOrCreditAsync(scope.ServiceProvider, clientSn, stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Payment timeout query failed, skip close ClientSn={ClientSn}", clientSn);
            }
        }
    }

    private static async Task CloseOrCreditAsync(IServiceProvider services, string clientSn, CancellationToken stoppingToken)
    {
        var uow = services.GetRequiredService<IUnitOfWork>();
        using var _ = uow.As<GeexDbContext>().DisableAllDataFilters();
        var payment = uow.Query<Payment>().FirstOrDefault(x => x.ClientSn == clientSn);
        if (payment == null) return;
        if (payment.Status != PaymentStatusEnum.Pending && payment.Status != PaymentStatusEnum.Paying) return;
        if (payment.ExpireAt == null || payment.ExpireAt > DateTimeOffset.UtcNow) return;

        uow.Attach(payment);
        var provider = services.GetServices<IPaymentProvider>().FirstOrDefault(x => x.Provider == payment.Provider)
            ?? throw new BusinessException(GeexExceptionType.OnPurpose, message: $"Payment provider '{payment.Provider.Name}' is not registered.");
        var query = await provider.QueryPaymentAsync(payment, stoppingToken);
        if (query.Status == PaymentStatusEnum.Succeeded)
        {
            payment.ApplyProviderStatus(query.Status, query.TransactionId, query.TradeNo);
            await uow.SaveChanges(stoppingToken);
            return;
        }

        PaymentProviderResult? cancelResult = null;
        Exception? cancelError = null;
        try
        {
            cancelResult = await provider.CancelPaymentAsync(payment, stoppingToken);
        }
        catch (Exception ex)
        {
            cancelError = ex;
        }

        var queryAfterClose = await provider.QueryPaymentAsync(payment, stoppingToken);
        if (queryAfterClose.Status == PaymentStatusEnum.Succeeded)
            payment.ApplyProviderStatus(queryAfterClose.Status, queryAfterClose.TransactionId, queryAfterClose.TradeNo);
        else if (cancelResult?.Success == true
                 || queryAfterClose.Status == PaymentStatusEnum.Closed
                 || queryAfterClose.Status == PaymentStatusEnum.Revoked)
            payment.MarkClosed();
        else if (cancelError != null)
            throw cancelError;
        else
            throw new BusinessException(GeexExceptionType.OnPurpose, message: cancelResult?.Message ?? "Cancel payment failed.");
        await uow.SaveChanges(stoppingToken);
    }
}
