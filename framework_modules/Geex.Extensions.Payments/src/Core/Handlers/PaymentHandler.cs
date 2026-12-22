using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Infrastructure;
using Geex.Extensions.Payments.Requests;
using MediatX;
using MongoDB.Bson;
using MongoDB.Driver;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
    IRequestHandler<CompletePaymentRequest, IPayment>,
    IRequestHandler<CreatePaymentRefundRequest, IPaymentRefund>,
    IRequestHandler<SyncPaymentRefundRequest, IPaymentRefund>,
    IRequestHandler<CompletePaymentRefundRequest, IPaymentRefund>
{
    private readonly IEnumerable<IPaymentProvider> _providers;
    private readonly PaymentsModuleOptions _options;
    private readonly PaymentNotifyUrlResolver _notifyUrlResolver;

    public PaymentHandler(
        IUnitOfWork uow,
        IEnumerable<IPaymentProvider> providers,
        PaymentsModuleOptions options,
        PaymentNotifyUrlResolver notifyUrlResolver)
    {
        Uow = uow;
        _providers = providers;
        _options = options;
        _notifyUrlResolver = notifyUrlResolver;
    }

    public IUnitOfWork Uow { get; }

    public async Task<CreatePaymentResult> Handle(CreatePaymentRequest request, CancellationToken cancellationToken)
    {
        if (request.Amount <= 0)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Payment amount must be greater than zero.");
        if (string.IsNullOrWhiteSpace(request.Subject))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Payment subject is required.");

        var clientSn = $"PAY{ObjectId.GenerateNewId()}";
        var payment = new Payment(request, clientSn, _options);
        ValidateAmount(payment, request.Amount);
        var provider = ResolveProvider(payment.Provider);
        var prepay = await provider.CreatePaymentAsync(payment, request.Channel, new PaymentCreateContext
        {
            AuthCode = request.AuthCode,
            NotifyUrl = _notifyUrlResolver.GetPaymentNotifyUrl(payment.Provider),
            RefundNotifyUrl = _notifyUrlResolver.GetRefundNotifyUrl(payment.Provider),
        }, cancellationToken);
        Uow.Attach(payment);
        payment.MarkPaying(prepay.PrepayId, prepay.TradeNo);
        prepay.OutTradeNo = payment.ClientSn;
        return new CreatePaymentResult(payment, prepay);
    }

    public Task<IPayment?> Handle(GetPaymentRequest request, CancellationToken cancellationToken)
        => Task.FromResult(Uow.Query<Payment>().FirstOrDefault(x => x.ClientSn == request.ClientSn) as IPayment);

    public Task<IPaymentRefund?> Handle(GetPaymentRefundRequest request, CancellationToken cancellationToken)
        => Task.FromResult(Uow.Query<PaymentRefund>().FirstOrDefault(x => x.RefundRequestNo == request.RefundRequestNo) as IPaymentRefund);

    public async Task<IPayment> Handle(ClosePaymentRequest request, CancellationToken cancellationToken)
    {
        var payment = GetRequiredPayment(request.ClientSn);
        payment.EnsureNotUnderReview();
        var provider = ResolveProvider(payment.Provider);
        var result = await provider.CancelPaymentAsync(payment, cancellationToken);
        if (!result.Success)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: result.Message ?? "Cancel payment failed.");
        payment.MarkClosed();
        return payment;
    }

    public async Task<IPayment> Handle(RevokePaymentRequest request, CancellationToken cancellationToken)
    {
        var payment = GetRequiredPayment(request.ClientSn);
        payment.EnsureNotUnderReview();
        var provider = ResolveProvider(payment.Provider);
        var result = await provider.RevokePaymentAsync(payment, cancellationToken);
        if (!result.Success)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: result.Message ?? "Revoke payment failed.");
        payment.MarkRevoked();
        return payment;
    }

    public async Task<IPayment> Handle(SyncPaymentRequest request, CancellationToken cancellationToken)
    {
        var payment = GetRequiredPayment(request.ClientSn);
        if (payment.Status == PaymentStatusEnum.Revoked || payment.Status == PaymentStatusEnum.Failed ||
            payment.Status == PaymentStatusEnum.RefundReported) return payment;
        var provider = ResolveProvider(payment.Provider);
        var query = await provider.QueryPaymentAsync(payment, cancellationToken);
        payment.ApplyProviderStatus(query.Status, query.TransactionId, query.TradeNo);
        return payment;
    }

    public async Task<IPayment> Handle(CompletePaymentRequest request, CancellationToken cancellationToken)
    {
        var payment = GetRequiredPayment(request.ClientSn);
        payment.MarkSucceeded(request.TransactionId);
        return payment;
    }

    private static void ValidateAmount(IPayment payment, decimal amount)
    {
        if (payment.Provider == PaymentProviderEnum.Wechat || payment.Provider == PaymentProviderEnum.Shouqianba || payment.Currency == "CNY")
            CnyAmount.ToFen(amount, payment.Provider == PaymentProviderEnum.Wechat ? int.MaxValue : long.MaxValue);
    }

    public async Task<IPaymentRefund> Handle(CreatePaymentRefundRequest request, CancellationToken cancellationToken)
    {
        if (request.Amount <= 0)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Refund amount must be greater than zero.");

        var payment = GetRequiredPayment(request.ClientSn);
        if (payment.Status != PaymentStatusEnum.Succeeded)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Only succeeded payments can be refunded.");
        ValidateAmount(payment, payment.Amount);
        ValidateAmount(payment, request.Amount);
        if (request.Amount > payment.RemainingRefundableAmount)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Refund amount exceeds remaining refundable amount.");

        foreach (var policy in Uow.ServiceProvider.GetServices<IPaymentRefundPolicy>())
            await policy.ValidateAsync(payment, request, cancellationToken);

        var provider = ResolveProvider(payment.Provider);
        var reservation = request.Reservation;
        if (reservation != null && reservation.BusinessOrderId != payment.BusinessOrderId)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Refund order does not match payment.");
        if (Uow.DbContext.Session.IsInTransaction || Uow.DbContext.IsInExplicitTransaction)
            throw new InvalidOperationException("A refund must be submitted outside an existing transaction.");
        if ((reservation != null || payment.Provider == PaymentProviderEnum.Wechat) && !Uow.DbContext.SupportTransaction)
            throw new InvalidOperationException("Refund reservations require a transactional database.");

        var refundRequestNo = request.RefundRequestNo ?? $"REF{ObjectId.GenerateNewId()}";
        var refund = new PaymentRefund(payment, request, refundRequestNo);
        using var submission = provider.PrepareRefund(payment, refund);
        cancellationToken.ThrowIfCancellationRequested();
        Uow.Attach(refund);
        if (submission.Fingerprint is { } fingerprint) refund.RecordAttempt(fingerprint, DateTimeOffset.UtcNow);
        payment.ApplyRefund(refund.Amount);
        // 必须在渠道调用前提交. 后续进程退出/超时/写入失败时可按同一退款号继续查单.
        await SaveReservationAsync(reservation == null ? null : reservation.ReserveAsync, cancellationToken);
        return await SubmitReservedAsync(payment, refund, submission, reservation);
    }

    private async Task<IPaymentRefund> SubmitReservedAsync(Payment payment, PaymentRefund refund,
        PaymentRefundSubmission submission, IPaymentRefundReservation? reservation)
    {
        PaymentRefundResult result;
        try
        {
            // 本地已提交的申请不能因浏览器离开而取消发送. 传输超时仍由渠道客户端限制.
            result = await submission.SendAsync(CancellationToken.None);
        }
        catch (Exception error)
        {
            Uow.ServiceProvider.GetRequiredService<ILogger<PaymentHandler>>().LogWarning(error,
                "Refund submission result is unknown. Reconcile {RefundRequestNo}", refund.RefundRequestNo);
            return refund;
        }

        if (result.Status == PaymentRefundStatusEnum.Rejected)
        {
            refund.Reject();
            payment.ReleaseRefund(refund.Amount);
            await SaveReservationAsync(reservation == null ? null : reservation.ReleaseAsync, CancellationToken.None);
            throw new BusinessException(GeexExceptionType.OnPurpose, message: result.Message ?? "Refund rejected.");
        }

        var status = result.Status ?? (!result.Success ? PaymentRefundStatusEnum.Pending :
            result.RefundTradeNo != null ? PaymentRefundStatusEnum.Succeeded : PaymentRefundStatusEnum.Processing);
        refund.ApplyProviderStatus(status, result.RefundTradeNo, result.TradeNo);
        return refund;
    }

    private async Task SaveReservationAsync(Func<CancellationToken, Task>? persist, CancellationToken ct)
    {
        if (persist != null) Uow.DbContext.PersistingTransaction += persist;
        try { await Uow.SaveChanges(ct); }
        finally { if (persist != null) Uow.DbContext.PersistingTransaction -= persist; }
    }

    public async Task<IPaymentRefund> Handle(SyncPaymentRefundRequest request, CancellationToken cancellationToken)
    {
        var refund = GetRequiredRefund(request.RefundRequestNo);
        if (refund.Status == PaymentRefundStatusEnum.Rejected || refund.Status == PaymentRefundStatusEnum.Succeeded ||
            refund.Status == PaymentRefundStatusEnum.Closed) return refund;
        var payment = GetRequiredPayment(refund.ClientSn);
        var provider = ResolveProvider(payment.Provider);
        var query = await provider.QueryRefundAsync(payment, refund, cancellationToken);
        if (query.MissingSubmissionFingerprint is { } missing && missing == refund.SubmissionFingerprint &&
            request.ResumeReservation is { } reservation)
            return await ResumeMissingAsync(payment, refund, provider, reservation, cancellationToken);
        refund.ApplyProviderStatus(query.Status, query.RefundTradeNo, query.TradeNo);
        return refund;
    }

    private async Task<IPaymentRefund> ResumeMissingAsync(Payment payment, PaymentRefund refund, IPaymentProvider provider,
        IPaymentRefundReservation reservation, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (refund.Status != PaymentRefundStatusEnum.Pending || refund.SubmissionFingerprint == null ||
            refund.NextSubmissionOn == null || refund.NextSubmissionOn > now || refund.RefundTradeNo != null ||
            payment.Status != PaymentStatusEnum.Succeeded || payment.BusinessOrderId != reservation.BusinessOrderId ||
            payment.Id != refund.PaymentId || payment.RefundedAmount < refund.Amount) return refund;
        var db = Uow.DbContext;
        if (!db.SupportTransaction || db.Session.IsInTransaction || db.IsInExplicitTransaction)
            throw new InvalidOperationException("Refund recovery requires an independent transaction.");
        using var submission = provider.PrepareRefund(payment, refund);
        if (submission.Fingerprint != refund.SubmissionFingerprint)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "退款参数与原申请不一致, 请按原号核实.");
        var attempt = refund.SubmissionAttempts;
        refund.RecordAttempt(submission.Fingerprint, now);
        // 与回调和其他执行者竞争同一条记录, 先提交下一次允许发送的时间, 再执行外部调用.
        async Task ClaimAsync(CancellationToken token)
        {
            var current = await db.Collection<PaymentRefund>().Find(db.Session, x => x.Id == refund.Id &&
                x.Status == PaymentRefundStatusEnum.Pending && x.SubmissionAttempts == attempt &&
                x.SubmissionFingerprint == submission.Fingerprint && x.NextSubmissionOn <= now).AnyAsync(token);
            if (!current) throw new InvalidOperationException("Refund recovery is already claimed or obsolete.");
        }
        await SaveReservationAsync(ClaimAsync, ct);
        return await SubmitReservedAsync(payment, refund, submission, reservation);
    }

    public async Task<IPaymentRefund> Handle(CompletePaymentRefundRequest request, CancellationToken cancellationToken)
    {
        var refund = GetRequiredRefund(request.RefundRequestNo);
        refund.ApplyProviderStatus(request.Status ?? PaymentRefundStatusEnum.Succeeded, request.RefundTradeNo);
        return refund;
    }

    private Payment GetRequiredPayment(string clientSn)
        => Uow.Query<Payment>().FirstOrDefault(x => x.ClientSn == clientSn)
           ?? throw new BusinessException(GeexExceptionType.OnPurpose, message: $"Payment '{clientSn}' not found.");

    private PaymentRefund GetRequiredRefund(string refundRequestNo)
        => Uow.Query<PaymentRefund>().FirstOrDefault(x => x.RefundRequestNo == refundRequestNo)
           ?? throw new BusinessException(GeexExceptionType.OnPurpose, message: $"Payment refund '{refundRequestNo}' not found.");

    private IPaymentProvider ResolveProvider(PaymentProviderEnum provider)
        => _providers.FirstOrDefault(x => x.Provider == provider)
           ?? throw new BusinessException(GeexExceptionType.OnPurpose, message: $"Payment provider '{provider.Name}' is not registered.");
}
