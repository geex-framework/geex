using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Entities.Exceptions;

namespace Geex.Extensions.Payments.Core.Handlers;

internal abstract record RefundAttempt(PaymentRefund Refund)
{
    internal sealed record Existing(PaymentRefund Refund) : RefundAttempt(Refund);
    internal sealed record Reserved(PaymentRefund Refund, Payment Payment, IPaymentProvider Provider) : RefundAttempt(Refund);
}

// 先持久化请求号和占额, 再调用不可回滚的渠道. 只允许重试数据库事务.
internal sealed class PaymentAttempts(IUnitOfWork caller)
{
    internal static void ValidateRequestNo(string no, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(no) || no.Length > maxLength || no != no.Trim())
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"请求号须为 1 至 {maxLength} 个字符且首尾无空白.");
    }

    private static void ValidateNewAmount(Payment payment, string requestNo, decimal? refundAmount = null)
    {
        try
        {
            if (refundAmount is { } amount)
            {
                payment.RequireRefundAmount(amount);
                payment.Provider.ValidateRefundAmounts(payment.Amount, amount);
            }
            else
            {
                if (payment.Amount <= 0)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "支付金额必须为正数.");
                payment.Provider.ValidateChannelAmount(payment.Amount);
            }
        }
        catch (BusinessException error) when (error.ExceptionCode == GeexExceptionType.ValidationFailed.Value ||
                                              error.ExceptionCode == GeexExceptionType.Conflict.Value)
        {
            throw new RequestNotRegisteredException(requestNo, error);
        }
    }

    private string? TenantCode => caller.ServiceProvider.GetRequiredService<ICurrentTenant>().Code;

    // 历史宿主单的 null 与空串在联合唯一索引中是两个不同的键.
    private static T? UniqueAttempt<T>(IQueryable<T> matches, string kind) where T : class
        => matches.Take(2).ToList() switch
        {
            [] => null,
            [var attempt] => attempt,
            _ => throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"当前租户的{kind}请求号重复, 请核对历史交易记录."),
        };

    internal static PaymentRefund? FindRefund(IUnitOfWork work, string? tenant, string requestNo)
        => UniqueAttempt(work.Query<PaymentRefund>().InTenant(tenant).Where(x => x.RefundRequestNo == requestNo), "退款");

    internal Task<(Payment Payment, IPaymentProvider? Provider)> Start(CreatePaymentRequest request,
        PaymentsModuleOptions options, Func<PaymentProviderEnum, IPaymentProvider> resolve, CancellationToken token)
        => SaveAsync<(Payment, IPaymentProvider?)>(async work =>
        {
            var tenant = TenantCode;
            var existing = UniqueAttempt(work.Query<Payment>().InTenant(tenant).Where(x => x.RequestNo == request.RequestNo), "支付");
            if (existing is not null)
            {
                existing.EnsureSameAttempt(request);
                return (existing, null);
            }
            var payment = new Payment(request, $"PAY{ObjectId.GenerateNewId()}", options);
            ValidateNewAmount(payment, request.RequestNo);
            PaymentOrders.Register(work, payment, request);
            payment.Dispatch = new PaymentDispatch { ManagedByOrder = request.BusinessOrderRevision != null };
            var provider = await resolve(payment.Provider).PreparePaymentAsync(request, token);
            return (work.Attach(payment), provider);
        }, token);

    // 以查单时的版本领取. 若回执或其他发送者已推进版本, 本次只能回读, 不能在新版本上套用旧的未送达结论.
    internal Task<(Payment Payment, IPaymentProvider? Provider)> ClaimPayment(Payment observed, IPaymentProvider? prepared,
        Func<PaymentProviderEnum, IPaymentProvider> resolve, bool confirmedNotDelivered, CancellationToken token)
        => SaveAsync<(Payment, IPaymentProvider?)>(async work =>
        {
            var payment = work.Query<Payment>().InTenant(TenantCode).Single(x => x.Id == observed.Id);
            if (payment.Revision != observed.Revision || payment.Status != PaymentStatusEnum.Pending || payment.Cancellation != null ||
                payment.Dispatch is not { } dispatch || !dispatch.CanClaim(confirmedNotDelivered))
                return (payment, null);

            var provider = prepared;
            if (provider == null)
            {
                if (!payment.CanRecover)
                {
                    payment.CloseIfExpiredBeforeDispatch();
                    return (payment, null);
                }
                PaymentOrders.ValidatePaymentRecovery(work, payment, dispatch.ManagedByOrder);
                provider = await resolve(payment.Provider).PreparePaymentAsync(payment.OriginalRequest(), token);
            }
            if (payment.IsExpired)
            {
                payment.CloseIfExpiredBeforeDispatch();
                return (payment, null);
            }
            payment.Dispatch = dispatch.Claim();
            payment.MarkRevisionChanged();
            return (payment, provider);
        }, token);

    internal Task<Payment> SavePrepay(string clientSn, PaymentPrepayResult result, CancellationToken token)
        => SaveAsync(async work =>
        {
            var payment = work.Query<Payment>().InTenant(TenantCode).Single(x => x.ClientSn == clientSn);
            if (PaymentStatusEnum.Succeeded == result.ConfirmedStatus && payment.IsOpen)
                await GuardTransition(work, payment, token);
            payment.MarkPaying(result.PrepayId, result.TradeNo, result.CodeUrl);
            if (result.ConfirmedStatus is { } status)
                payment.ApplyProviderStatus(status, result.TradeNo, result.TradeNo);
            result.Callback?.Register(work);
            return payment;
        }, token);

    internal Task<Payment> ClaimCancellation(Payment observed, string revision, bool revoke, bool expired,
        CancellationToken token)
        => SaveAsync(work =>
        {
            var payment = work.Query<Payment>().InTenant(TenantCode).Single(x => x.Id == observed.Id);
            if (!expired) PaymentOrders.RequireStandalone(work, payment);
            payment.ClaimCancellation(revision, revoke);
            return Task.FromResult(payment);
        }, token);

    internal Task<Payment> CompleteCancellation(string id, PaymentCancellation claim, bool confirmed)
        => SaveAsync(work =>
        {
            var payment = work.Query<Payment>().InTenant(TenantCode).Single(x => x.Id == id);
            payment.CompleteCancellation(claim, confirmed);
            return Task.FromResult(payment);
        }, CancellationToken.None);

    internal Task<RefundAttempt> Reserve(CreatePaymentRefundRequest request,
        Func<PaymentProviderEnum, IPaymentProvider> resolve, CancellationToken token)
    {
        // 业务申请和占额同事务落库. 独立退款仍在单独工作单元登记, 便于调用超时后按号核实.
        if (request.BusinessRequestId is null) return SaveAsync(ReserveIn, token);
        if (!caller.DbContext.TryEnsureTransaction())
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "业务退款需要数据库事务支持.");
        return ReserveIn(caller);

        async Task<RefundAttempt> ReserveIn(IUnitOfWork work)
        {
            var tenant = TenantCode;
            var payment = work.Query<Payment>().InTenant(tenant).SingleOrDefault(x => x.ClientSn == request.ClientSn)
                ?? throw new BusinessException(GeexExceptionType.NotFound, message: "当前租户下未找到支付单.");
            var existing = FindRefund(work, tenant, request.RefundRequestNo);
            if (existing is not null)
            {
                existing.EnsureSameAttempt(request);
                return new RefundAttempt.Existing(existing);
            }
            ValidateRequestNo(request.RefundRequestNo, 20);
            PaymentOrders.ValidateRefund(work, payment, request);
            var tracked = caller.DbContext.GetTrackedRevision<Payment>(payment.Id);
            if (tracked.HasUncommittedChanges)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "支付单有未提交的变更, 请先提交当前事务再申请新退款.");
            // 只允许同号回读. 竞争者不能在新余额上自动重新申请.
            if (request.Revision != (payment.Revision ?? "") ||
                tracked.OriginalRevision != null && tracked.OriginalRevision != payment.Revision)
                throw new RequestNotRegisteredException(request.RefundRequestNo,
                    new BusinessException(GeexExceptionType.Conflict, message: "剩余可退金额已变化, 请刷新后重新填写."));
            ValidateNewAmount(payment, request.RefundRequestNo, request.Amount);
            var provider = await resolve(payment.Provider).PrepareRefundAsync(request, token);
            return new RefundAttempt.Reserved(new PaymentRefund(payment, request, work), payment, provider);
        }
    }

    internal Task<RefundAttempt> ClaimRefund(PaymentRefund observed, IPaymentProvider? prepared,
        Func<PaymentProviderEnum, IPaymentProvider> resolve, bool confirmedNotDelivered, CancellationToken token)
        => SaveAsync<RefundAttempt>(async work =>
        {
            var refund = FindRefund(work, TenantCode, observed.RefundRequestNo);
            if (refund?.Id != observed.Id)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "原退款记录已变化, 请核实原交易.");
            if (refund.Revision != observed.Revision || !refund.IsOpen || refund.RefundTradeNo != null ||
                refund.Dispatch is not { } dispatch || !dispatch.CanClaim(confirmedNotDelivered))
                return new RefundAttempt.Existing(refund);

            var payment = work.Query<Payment>().InTenant(TenantCode).Single(x => x.Id == refund.PaymentId);
            var request = refund.OriginalRequest(payment);
            PaymentOrders.ValidateRefund(work, payment, request, recovering: true);
            payment.Provider.ValidateRefundAmounts(payment.Amount, request.Amount);
            var provider = prepared ?? await resolve(payment.Provider).PrepareRefundAsync(request, token);
            refund.Dispatch = dispatch.Claim();
            refund.MarkRevisionChanged();
            return new RefundAttempt.Reserved(refund, payment, provider);
        }, token);

    internal Task<PaymentRefund> Settle(string refundRequestNo, PaymentRefundResult result, CancellationToken token)
        => SaveAsync(async work =>
        {
            var tenant = TenantCode;
            var refund = FindRefund(work, tenant, refundRequestNo)
                ?? throw new BusinessException(GeexExceptionType.NotFound, message: "当前租户下未找到退款单.");
            var payment = work.Query<Payment>().Single(x => x.Id == refund.PaymentId);
            if (result.ConfirmedNotDelivered) return refund;
            await ApplyRefund(work, payment, refund, result.Status, result.RefundTradeNo, result.TradeNo, token);
            result.Callback?.Register(work);
            return refund;
        }, token);

    internal Task<bool> ReceivePayment(CompletePaymentRequest receipt, PaymentProviderEnum provider,
        CancellationToken token, Func<IPayment, bool>? matches = null)
        => SaveAsync(async work =>
        {
            var payment = work.Query<Payment>().InTenant(TenantCode).SingleOrDefault(x => x.ClientSn == receipt.ClientSn);
            if (payment is null || payment.Provider != provider || matches?.Invoke(payment) == false) return false;
            await CompletePayment(work, payment, receipt.TransactionId, token);
            return true;
        }, token);

    internal Task<bool> ReceiveRefund(CompletePaymentRefundRequest receipt, PaymentProviderEnum provider, CancellationToken token)
        => SaveAsync(async work =>
        {
            var refund = FindRefund(work, TenantCode, receipt.RefundRequestNo);
            if (refund is null || receipt.ClientSn is not null && refund.ClientSn != receipt.ClientSn) return false;
            var payment = work.Query<Payment>().InTenant(TenantCode).SingleOrDefault(x => x.Id == refund.PaymentId);
            if (payment is null || payment.ClientSn != refund.ClientSn || payment.Provider != provider) return false;
            await ApplyRefund(work, payment, refund, receipt.Status ?? PaymentRefundStatusEnum.Succeeded,
                receipt.RefundTradeNo, null, token);
            return true;
        }, token);

    internal static async Task CompletePayment(IUnitOfWork work, Payment payment, string? transactionId, CancellationToken token)
    {
        if (payment.IsOpen) await GuardTransition(work, payment, token);
        payment.MarkSucceeded(transactionId);
    }

    internal static async Task ApplyRefund(IUnitOfWork work, Payment payment, PaymentRefund refund,
        PaymentRefundStatusEnum status, string? refundTradeNo, string? tradeNo, CancellationToken token)
    {
        if (!refund.IsOpen) return;
        if (status == PaymentRefundStatusEnum.Succeeded || status == PaymentRefundStatusEnum.Failed)
        {
            // 退款和支付可能在另一请求结算的前后分别读出. 余额还可能已被其他退款重新占用.
            await GuardTransition(work, payment, token);
            await GuardTransition(work, refund, token);
        }
        refund.ApplyProviderStatus(payment, status, refundTradeNo, tradeNo);
    }

    // Geex 在保存实体前分发领域事件. 先在当前事务中按版本取得写入权, 避免并发回执重复触发履约.
    internal static async Task GuardTransition<T>(IUnitOfWork work, T entity, CancellationToken token) where T : IRevisioned
    {
        var context = work.DbContext;
        context.RequireDomainEventSuccess = true;
        if (!context.TryEnsureTransaction())
            throw new InvalidOperationException("支付状态变更需要数据库事务支持.");
        var guard = Builders<T>.Filter.Eq(x => x.Id, entity.Id)
            & RevisionFilter.For<T>(entity.Revision);
        var now = DateTimeOffset.UtcNow;
        if (now.ToUnixTimeMilliseconds() == entity.ModifiedOn.ToUnixTimeMilliseconds())
            now = now.AddMilliseconds(1);
        var result = await context.Collection<T>().UpdateOneAsync(context.Session, guard,
            Builders<T>.Update.Set(x => x.ModifiedOn, now), cancellationToken: token);
        if (result.MatchedCount == 0)
            throw new RevisionConflictException(typeof(T), entity.Id, entity.Revision);
    }

    private static TimeSpan? RetryDelay(Exception error, int attempt)
    {
        if (attempt >= 4) return null;

        // 版本写入会包装驱动异常. 提交结果未知时, 只有持有原事务的 DbContext 可以重试提交.
        var cause = error is RevisionConflictException { InnerException: MongoException inner } ? inner : error;
        if (cause is MongoException mongo && mongo.HasErrorLabel("UnknownTransactionCommitResult")) return null;

        if (cause is MongoCommandException { Code: 112 } or MongoWriteException { WriteError.Code: 112 })
        {
            // 另一笔结算可能仍在处理提交前事件. 分散并发回执的重试时刻, 给先行事务留出提交或回滚的时间.
            var minimumMs = 100 << attempt;
            return TimeSpan.FromMilliseconds(Random.Shared.Next(minimumMs, minimumMs * 2));
        }

        return error is RevisionConflictException or MongoWriteException { WriteError.Category: ServerErrorCategory.DuplicateKey }
            ? TimeSpan.Zero : null;
    }

    private async Task<T> SaveAsync<T>(Func<IUnitOfWork, Task<T>> apply, CancellationToken token)
    {
        var delay = TimeSpan.Zero;
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token);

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
            catch (Exception error) when (RetryDelay(error, attempt) is { } nextDelay)
            {
                delay = nextDelay;
            }
        }
    }
}
