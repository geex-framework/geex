using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using MediatX;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities.Exceptions;

namespace Geex.Extensions.Payments.Core.Handlers;

// 先持久化请求号和占额, 再调用不可回滚的渠道. 只允许重试数据库事务.
internal sealed class PaymentAttempts(IUnitOfWork caller)
{
    internal static void ValidateRequestNo(string no, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(no) || no.Length > maxLength || no != no.Trim())
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"请求号须为 1 至 {maxLength} 个字符且首尾无空白.");
    }

    private string? TenantCode => caller.ServiceProvider.GetRequiredService<ICurrentTenant>().Code;

    internal Task<(Payment Payment, bool Created)> Start(CreatePaymentRequest request, PaymentsModuleOptions options, CancellationToken token)
        => Save(work =>
        {
            var tenant = TenantCode;
            var existing = work.Query<Payment>().FirstOrDefault(x => x.TenantCode == tenant && x.RequestNo == request.RequestNo);
            if (existing is not null)
            {
                existing.EnsureSameAttempt(request);
                return (existing, false);
            }
            return (new Payment(request, $"PAY{ObjectId.GenerateNewId()}", options, work), true);
        }, token);

    internal Task<Payment> SavePrepay(string clientSn, PaymentPrepayResult result, CancellationToken token)
        => Save(work =>
        {
            var payment = work.Query<Payment>().Single(x => x.ClientSn == clientSn);
            payment.MarkPaying(result.PrepayId, result.TradeNo, result.CodeUrl);
            return payment;
        }, token);

    internal Task<(Payment Payment, PaymentRefund Refund, bool Created)> Reserve(CreatePaymentRefundRequest request, CancellationToken token)
        => Save(work =>
        {
            var tenant = TenantCode;
            var payment = work.Query<Payment>().FirstOrDefault(x => x.TenantCode == tenant && x.ClientSn == request.ClientSn)
                ?? throw new BusinessException(GeexExceptionType.OnPurpose, message: "当前租户下未找到支付单.");
            var existing = work.Query<PaymentRefund>().FirstOrDefault(x => x.TenantCode == tenant && x.RefundRequestNo == request.RefundRequestNo);
            if (existing is not null)
            {
                existing.EnsureSameAttempt(request);
                return (payment, existing, false);
            }
            ValidateRequestNo(request.RefundRequestNo, 20);
            return (payment, new PaymentRefund(payment, request, work), true);
        }, token);

    internal Task<(Payment Payment, PaymentRefund Refund)> Settle(string refundRequestNo, PaymentRefundResult result, CancellationToken token)
        => SaveAsync(async work =>
        {
            var tenant = TenantCode;
            var refund = work.Query<PaymentRefund>().Single(x => x.TenantCode == tenant && x.RefundRequestNo == refundRequestNo);
            var payment = work.Query<Payment>().Single(x => x.Id == refund.PaymentId);
            await ApplyRefund(work, payment, refund, result.Status, result.RefundTradeNo, result.TradeNo, token);
            return (payment, refund);
        }, token);

    internal Task<T> Receive<T>(IRequest<T> receipt, CancellationToken token)
        => SaveAsync(work => work.Request(receipt, token), token);

    internal static async Task ApplyRefund(IUnitOfWork work, Payment payment, PaymentRefund refund,
        PaymentRefundStatusEnum status, string? refundTradeNo, string? tradeNo, CancellationToken token)
    {
        if (!refund.IsOpen) return;
        if (status == PaymentRefundStatusEnum.Succeeded || status == PaymentRefundStatusEnum.Failed)
            await GuardTransition(work, payment, token);
        refund.ApplyProviderStatus(payment, status, refundTradeNo, tradeNo);
    }

    // Geex 在保存实体前分发领域事件. 先在当前事务中按版本取得写入权, 避免并发回执重复触发履约.
    internal static async Task GuardTransition(IUnitOfWork work, Payment payment, CancellationToken token)
    {
        var context = work.DbContext;
        context.RequireDomainEventSuccess = true;
        if (!context.Session.IsInTransaction) context.Session.StartTransaction();
        var guard = Builders<Payment>.Filter.Eq(x => x.Id, payment.Id)
            & Builders<Payment>.Filter.Eq(x => x.Revision, payment.Revision);
        var now = DateTimeOffset.UtcNow;
        if (now.ToUnixTimeMilliseconds() == payment.ModifiedOn.ToUnixTimeMilliseconds())
            now = now.AddMilliseconds(1);
        var result = await context.Collection<Payment>().UpdateOneAsync(context.Session, guard,
            Builders<Payment>.Update.Set(x => x.ModifiedOn, now), cancellationToken: token);
        if (result.MatchedCount == 0)
            throw new RevisionConflictException(typeof(Payment), payment.Id, payment.Revision);
    }

    private Task<T> Save<T>(Func<IUnitOfWork, T> apply, CancellationToken token)
        => SaveAsync(work => Task.FromResult(apply(work)), token);

    private async Task<T> SaveAsync<T>(Func<IUnitOfWork, Task<T>> apply, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            using var scope = caller.ServiceProvider.CreateScope();
            using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantCode);
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.DbContext.RequireDomainEventSuccess = true;
            try
            {
                var result = await apply(work);
                await work.SaveChanges(token);
                return result;
            }
            catch (Exception ex) when (attempt < 4 && ex is RevisionConflictException
                or MongoWriteException { WriteError.Category: ServerErrorCategory.DuplicateKey }
                or MongoWriteException { WriteError.Code: 112 } or MongoCommandException { Code: 112 })
            {
                // 并发写入的胜者已确定, 用新工作单元复查同号请求或重新计算可退余额.
            }
        }
    }
}
