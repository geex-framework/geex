using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Infrastructure;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using MediatX;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;
using MongoDB.Entities.Exceptions;

namespace Geex.Extensions.Payments.Core.Handlers;

public class PaymentHandler :
    ICommonHandler<IPayment, Payment>,
    ICommonHandler<IPaymentRefund, PaymentRefund>,
    IRequestHandler<CreatePaymentRequest, CreatePaymentResult>,
    IRequestHandler<GetPaymentRequest, IPayment?>,
    IRequestHandler<GetPaymentRefundRequest, IPaymentRefund?>,
    IRequestHandler<ClosePaymentRequest, IPayment>,
    IRequestHandler<RevokePaymentRequest, IPayment>,
    IRequestHandler<SyncPaymentRequest, IPayment>,
    IRequestHandler<ConfirmPaymentReviewRequest, IPayment>,
    IRequestHandler<CompletePaymentRequest, IPayment>,
    IRequestHandler<CreatePaymentRefundRequest, IPaymentRefund>,
    IRequestHandler<SyncPaymentRefundRequest, IPaymentRefund>,
    IRequestHandler<CompletePaymentRefundRequest, IPaymentRefund>
{
    private readonly IEnumerable<IPaymentProvider> _providers;
    private readonly PaymentsModuleOptions _options;
    private readonly PaymentNotifyUrlResolver _notifyUrlResolver;
    private readonly PaymentAttempts _attempts;

    public PaymentHandler(
        IUnitOfWork uow,
        IEnumerable<IPaymentProvider> providers,
        PaymentsModuleOptions options,
        PaymentNotifyUrlResolver notifyUrlResolver)
    {
        Uow = uow;
        _attempts = new PaymentAttempts(uow);
        _providers = providers;
        _options = options;
        _notifyUrlResolver = notifyUrlResolver;
    }

    public IUnitOfWork Uow { get; }

    public async Task<CreatePaymentResult> Handle(CreatePaymentRequest request, CancellationToken cancellationToken)
    {
        PaymentAttempts.ValidateRequestNo(request.RequestNo, 64);
        if (request.Amount <= 0 || string.IsNullOrWhiteSpace(request.Subject))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "支付金额必须为正数且须填写支付主题.");
        var (payment, provider) = await _attempts.Start(request, _options, ResolveProvider, cancellationToken);
        if (provider is not null)
            payment = await SubmitPayment(payment, provider, request.AuthCode, false, cancellationToken);
        return TrackPayment(payment).Result();
    }

    private Payment TrackPayment(Payment payment)
    {
        var resolved = ResolveReplay(payment);
        if (!ReferenceEquals(resolved, payment)) return resolved;
        var tracked = Uow.Attach(payment);
        if (ReferenceEquals(tracked, payment)) Uow.DbContext.UpdateDbDataCache(payment);
        return tracked;
    }

    private async Task<Payment> SubmitPayment(Payment observed, IPaymentProvider? prepared, string? authCode,
        bool confirmedNotDelivered, CancellationToken token)
    {
        var (payment, provider) = await _attempts.ClaimPayment(observed, prepared, ResolveProvider, confirmedNotDelivered, token);
        if (provider == null) return payment;
        var prepay = await provider.CreatePaymentAsync(payment, payment.Channel, new PaymentCreateContext
        {
            AuthCode = authCode,
            NotifyUrl = _notifyUrlResolver.GetPaymentNotifyUrl(),
            RefundNotifyUrl = _notifyUrlResolver.GetRefundNotifyUrl(),
        }, token);
        return await _attempts.SavePrepay(payment.ClientSn, prepay, CancellationToken.None);
    }

    public Task<IPayment?> Handle(GetPaymentRequest request, CancellationToken cancellationToken)
        => Task.FromResult<IPayment?>(Uow.Query<Payment>().FirstOrDefault(x => x.ClientSn == request.ClientSn));

    public Task<IPaymentRefund?> Handle(GetPaymentRefundRequest request, CancellationToken cancellationToken)
        => Task.FromResult<IPaymentRefund?>(FindRefund(request.RefundRequestNo));

    public Task<IPayment> Handle(ClosePaymentRequest request, CancellationToken cancellationToken)
        => Cancel(GetRequiredPayment(request.ClientSn), request.Revision, revoke: false, expired: false, cancellationToken);

    public Task<IPayment> Handle(RevokePaymentRequest request, CancellationToken cancellationToken)
        => Cancel(GetRequiredPayment(request.ClientSn), request.Revision, revoke: true, expired: false, cancellationToken);

    private void RequireCommitted(Payment payment)
    {
        if (HasChanges(payment))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "支付单有未提交变更, 请先提交再操作.");
    }

    private async Task<IPayment> Cancel(Payment observed, string revision, bool revoke, bool expired, CancellationToken token)
    {
        RequireCommitted(observed);
        try
        {
            var payment = await _attempts.ClaimCancellation(observed, revision, revoke, expired, token);
            if (payment.Cancellation is not { } claim) return payment;

            // 渠道请求在两次独立提交之间. 超时或进程中断保留认领, 由同步或到期任务核实.
            var provider = ResolveProvider(payment.Provider);
            var result = claim.Revoke
                ? await provider.RevokePaymentAsync(payment, token)
                : await provider.CancelPaymentAsync(payment, token);
            // 未确认和相互矛盾的回执均不能解除独占.
            if (result.Success == result.ConfirmedRejected)
                throw new BusinessException(GeexExceptionType.ExternalError, message: "渠道结果未确认, 请同步原支付单.");
            var saved = await _attempts.CompleteCancellation(payment.Id, claim, result.Success);
            if (!result.Success)
                throw new BusinessException(GeexExceptionType.ValidationFailed,
                    result.Message is { } detail ? new BusinessException(detail) : null,
                    message: revoke ? "渠道拒绝撤销, 请核实原交易." : "渠道拒绝关闭, 请核实原交易.");
            return saved;
        }
        finally
        {
            DetachClean<Payment>(observed.Id);
        }
    }

    public async Task<IPayment> Handle(SyncPaymentRequest request, CancellationToken cancellationToken)
    {
        var payment = GetRequiredPayment(request.ClientSn);
        if (payment.CloseIfExpiredBeforeDispatch()) return payment;
        var dispatch = payment.CanRecover && !HasChanges(payment) ? payment.Dispatch : null;
        if (dispatch is not { StartedAt: null })
        {
            var query = await ResolveProvider(payment.Provider).QueryPaymentAsync(payment, cancellationToken);
            await ApplyQuery(payment, query, cancellationToken);
            if (dispatch?.CanRetry(query) != true) return payment;
        }

        Uow.DbContext.Detach(payment);
        return await SubmitPayment(payment, null, null, dispatch.StartedAt != null, cancellationToken);
    }

    internal async Task ResolveExpired(string clientSn, CancellationToken token)
    {
        var payment = GetRequiredPayment(clientSn);
        if (!payment.IsOpen || !payment.IsExpired || payment.CloseIfExpiredBeforeDispatch()) return;
        var query = await ResolveProvider(payment.Provider).QueryPaymentAsync(payment, token);
        if (payment.Cancellation == null && payment.CanRequestCancellation(query))
            await Cancel(payment, payment.Revision, revoke: false, expired: true, token);
        else
            await ApplyQuery(payment, query, token);
    }

    private async Task ApplyQuery(Payment payment, PaymentQueryResult query, CancellationToken token)
    {
        payment.ReconcileCancellation(query);
        if (query.ConfirmedNotDelivered) return;
        if (payment.IsOpen && query.Status == PaymentStatusEnum.Succeeded)
            await PaymentAttempts.GuardTransition(Uow, payment, token);
        payment.ApplyProviderStatus(query.Status, query.TransactionId, query.TradeNo);
    }

    public async Task<IPayment> Handle(ConfirmPaymentReviewRequest request, CancellationToken cancellationToken)
    {
        // 同一工作单元先前读到的待核实单可能已被回调补全交易号.
        var payment = GetRequiredPayment(request.ClientSn, refresh: true);
        if (payment.ReviewConfirmedAt is not null) return payment;
        payment.RequireRevision(request.Revision);
        RequireCommitted(payment);
        if (payment.Status != PaymentStatusEnum.ReviewRequired)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "支付单不处于待核实状态.");
        var query = await ResolveProvider(payment.Provider).QueryPaymentAsync(payment, cancellationToken);
        await PaymentAttempts.GuardTransition(Uow, payment, cancellationToken);
        payment.ConfirmReview(query);
        return payment;
    }

    public async Task<IPayment> Handle(CompletePaymentRequest request, CancellationToken cancellationToken)
    {
        var payment = GetRequiredPayment(request.ClientSn);
        if (payment.IsOpen) await PaymentAttempts.GuardTransition(Uow, payment, cancellationToken);
        payment.MarkSucceeded(request.TransactionId);
        return payment;
    }

    public async Task<IPaymentRefund> Handle(CreatePaymentRefundRequest request, CancellationToken cancellationToken)
    {
        var attempt = await _attempts.Reserve(request, ResolveProvider, cancellationToken);
        if (attempt is not RefundAttempt.Reserved reserved) return ResolveReplay(attempt.Refund);
        if (request.BusinessRequestId is null)
            return await SubmitRefund(reserved.Refund, reserved.Provider, false, cancellationToken);

        // 提交前只预检和占额. 提交后与恢复任务竞争同一待发记录, 领取时再核实已提交的业务决定.
        var tenantCode = Uow.ServiceProvider.GetRequiredService<ICurrentTenant>().Code;
        Uow.DbContext.AfterSave((typeof(PaymentRefund), reserved.Refund.Id), async () =>
        {
            using var tenant = Uow.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantCode);
            await SubmitRefund(reserved.Refund, reserved.Provider, false, CancellationToken.None);
        });
        return reserved.Refund;
    }

    private bool HasChanges<T>(T entity) where T : class, IRevisioned
        => Uow.DbContext.GetTrackedRevision<T>(entity.Id).HasUncommittedChanges;

    private void DetachClean<T>(string id) where T : class, IRevisioned
    {
        var tracked = Uow.DbContext.GetTrackedRevision<T>(id);
        if (tracked is { Entity: { } entity, HasUncommittedChanges: false }) Uow.DbContext.Detach(entity);
    }

    private async Task<PaymentRefund> SubmitRefund(PaymentRefund observed, IPaymentProvider? prepared,
        bool confirmedNotDelivered, CancellationToken token)
    {
        try
        {
            var attempt = await _attempts.ClaimRefund(observed, prepared, ResolveProvider, confirmedNotDelivered, token);
            if (attempt is not RefundAttempt.Reserved reserved) return ResolveReplay(attempt.Refund);
            var result = await reserved.Provider.RefundAsync(reserved.Payment, reserved.Refund, token);
            return await _attempts.Settle(observed.RefundRequestNo, result, CancellationToken.None);
        }
        finally
        {
            // 领取和结算在独立作用域中提交. 渠道超时也要让调用方重读原记录, 保留外层未提交的变更.
            DetachClean<Payment>(observed.PaymentId);
            DetachClean<PaymentRefund>(observed.Id);
        }
    }

    private T ResolveReplay<T>(T persisted) where T : class, IRevisioned
    {
        var tracked = Uow.DbContext.GetTrackedRevision<T>(persisted.Id);
        if (tracked.HasUncommittedChanges)
        {
            if (tracked.Entity == null || tracked.OriginalRevision != persisted.Revision)
                throw new RevisionConflictException(typeof(T), persisted.Id, tracked.OriginalRevision);
            return tracked.Entity;
        }
        if (tracked.Entity != null && tracked.OriginalRevision != persisted.Revision)
            Uow.DbContext.Detach(tracked.Entity);
        return persisted;
    }

    public async Task<IPaymentRefund> Handle(SyncPaymentRefundRequest request, CancellationToken cancellationToken)
    {
        var refund = GetRequiredRefund(request.RefundRequestNo);
        if (request.ExpectedId != null && request.ExpectedId != refund.Id)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "退款记录与当前选择不一致, 请刷新后重试.");
        if (!refund.IsOpen) return refund;
        var payment = GetRequiredPayment(refund.ClientSn);
        var dispatch = refund.RefundTradeNo == null && !HasChanges(refund) && !HasChanges(payment) ? refund.Dispatch : null;
        if (dispatch is not { StartedAt: null })
        {
            var query = await ResolveProvider(payment.Provider).QueryRefundAsync(payment, refund, cancellationToken);
            if (!query.ConfirmedNotDelivered)
                await PaymentAttempts.ApplyRefund(Uow, payment, refund, query.Status, query.RefundTradeNo, query.TradeNo, cancellationToken);
            if (dispatch?.CanRetry(query) != true) return refund;
        }

        return await SubmitRefund(refund, null, dispatch.StartedAt != null, cancellationToken);
    }

    public async Task<IPaymentRefund> Handle(CompletePaymentRefundRequest request, CancellationToken cancellationToken)
    {
        var refund = GetRequiredRefund(request.RefundRequestNo);
        if (request.ClientSn != null && refund.ClientSn != request.ClientSn)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "退款回执与支付单不匹配.");
        if (refund.IsOpen)
            await PaymentAttempts.ApplyRefund(Uow, GetRequiredPayment(refund.ClientSn), refund,
                request.Status ?? PaymentRefundStatusEnum.Succeeded, request.RefundTradeNo, null, cancellationToken);
        return refund;
    }

    private Payment GetRequiredPayment(string clientSn, bool refresh = false)
    {
        var query = Uow.Query<Payment>();
        if (refresh) query = query.AsNoTracking();
        var payment = query.FirstOrDefault(x => x.ClientSn == clientSn)
            ?? throw new BusinessException(GeexExceptionType.NotFound, message: $"Payment '{clientSn}' not found.");
        return refresh ? TrackPayment(payment) : payment;
    }

    private PaymentRefund? FindRefund(string refundRequestNo)
    {
        var tenant = Uow.ServiceProvider.GetRequiredService<ICurrentTenant>().Code;
        return PaymentAttempts.FindRefund(Uow, tenant, refundRequestNo);
    }

    private PaymentRefund GetRequiredRefund(string refundRequestNo)
        => FindRefund(refundRequestNo)
           ?? throw new BusinessException(GeexExceptionType.NotFound, message: $"Payment refund '{refundRequestNo}' not found.");

    private IPaymentProvider ResolveProvider(PaymentProviderEnum provider)
        => _providers.FirstOrDefault(x => x.Provider == provider)
           ?? throw new BusinessException(GeexExceptionType.OnPurpose, message: $"Payment provider '{provider.Name}' is not registered.");
}
