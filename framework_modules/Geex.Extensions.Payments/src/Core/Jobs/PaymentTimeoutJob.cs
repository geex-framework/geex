using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.BackgroundJob.Core;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using System.Runtime.CompilerServices;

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
        await foreach (var clientSn in DuePayments(serviceProvider, DateTimeOffset.UtcNow, stoppingToken))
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

    private static async IAsyncEnumerable<string> DuePayments(IServiceProvider services, DateTimeOffset now,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var filters = uow.As<GeexDbContext>().DisableAllDataFilters();
        var payments = uow.DbContext.Collection<Payment>();
        var f = Builders<Payment>.Filter;
        var due = f.In(x => x.Status, new[] { PaymentStatusEnum.Pending, PaymentStatusEnum.Paying }) &
            f.Ne(x => x.ExpireAt, null) & f.Lte(x => x.ExpireAt, now);
        var remaining = due;
        const int batchSize = 100;
        while (true)
        {
            var batch = await payments.Find(remaining).SortBy(x => x.ExpireAt).ThenBy(x => x.Id)
                .Project(x => new { x.ExpireAt, x.Id, x.ClientSn }).Limit(batchSize).ToListAsync(ct);
            foreach (var item in batch) yield return item.ClientSn;
            if (batch.Count < batchSize) yield break;
            var last = batch[^1];
            remaining = due & (f.Gt(x => x.ExpireAt, last.ExpireAt) |
                (f.Eq(x => x.ExpireAt, last.ExpireAt) & f.Gt(x => x.Id, last.Id)));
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
        if (query.Status == PaymentStatusEnum.Succeeded || query.Status == PaymentStatusEnum.RefundReported)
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
        if (queryAfterClose.Status == PaymentStatusEnum.Succeeded || queryAfterClose.Status == PaymentStatusEnum.RefundReported)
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
