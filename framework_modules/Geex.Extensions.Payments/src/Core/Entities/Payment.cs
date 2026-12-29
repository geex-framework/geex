using System.Security.Cryptography;
using System.Text;
using Geex.Extensions.Payments.Events;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using Geex.Storage;
using MongoDB.Entities;

namespace Geex.Extensions.Payments.Core.Entities;

public partial class Payment : Entity<Payment>, ITenantFilteredEntity, IPayment, IRevisioned
{
    [Obsolete("for internal use only.", false)]
    internal Payment() { }

    public Payment(CreatePaymentRequest request, string clientSn, PaymentsModuleOptions options, IUnitOfWork? uow = null)
    {
        RequestNo = request.RequestNo;
        ClientSn = clientSn;
        BusinessOrderId = request.BusinessOrderId;
        Provider = request.Provider ?? (options.UseVirtualTransaction ? PaymentProviderEnum.Virtual : PaymentProviderEnum.Shouqianba);
        Channel = request.Channel;
        Amount = request.Amount;
        Currency = options.DefaultCurrency;
        Subject = request.Subject;
        AuthCodeDigest = Digest(request.AuthCode);
        ExpireAt = options.PaymentExpireMinutes <= 0
            ? DateTimeOffset.UtcNow.AddSeconds(-1)
            : DateTimeOffset.UtcNow.AddMinutes(options.PaymentExpireMinutes);
        uow?.Attach(this);
    }

    public string RequestNo { get; private set; } = string.Empty;
    public string ClientSn { get; private set; } = string.Empty;
    public string? BusinessOrderId { get; private set; }
    public PaymentProviderEnum Provider { get; private set; } = PaymentProviderEnum.Virtual;
    public PaymentChannelEnum Channel { get; private set; } = PaymentChannelEnum.Precreate;
    public PaymentStatusEnum Status { get; private set; } = PaymentStatusEnum.Pending;
    public decimal Amount { get; private set; }
    public decimal RefundedAmount { get; private set; }
    public decimal ReservedRefundAmount { get; private set; }
    public decimal RemainingRefundableAmount => Status == PaymentStatusEnum.Succeeded
        ? Amount - RefundedAmount - ReservedRefundAmount : 0m;
    public string Currency { get; private set; } = "CNY";
    public string Subject { get; private set; } = string.Empty;
    public string? CodeUrl { get; private set; }
    public string? PrepayId { get; private set; }
    public string? TradeNo { get; private set; }
    public string? TransactionId { get; private set; }
    public DateTimeOffset? PaidAt { get; private set; }
    public DateTimeOffset? ExpireAt { get; private set; }
    public string? ReviewReason { get; private set; }
    public DateTimeOffset? ReviewStartedAt { get; private set; }
    public DateTimeOffset? ReviewConfirmedAt { get; private set; }
    public string TenantCode { get; set; } = string.Empty;
    public string Revision { get; set => field = value ?? ""; } = "";
    internal bool IsOpen => Status == PaymentStatusEnum.Pending || Status == PaymentStatusEnum.Paying;

    private static string? Digest(string? value) => value is null ? null
        : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal void EnsureSameAttempt(CreatePaymentRequest request)
    {
        if (request.Amount != Amount || request.Subject != Subject || request.BusinessOrderId != BusinessOrderId
            || request.Channel != Channel || (request.Provider != null && request.Provider != Provider)
            || Digest(request.AuthCode) != AuthCodeDigest)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "支付请求号已用于其他支付参数.");
    }

    internal bool IsExpired => ExpireAt <= DateTimeOffset.UtcNow;

    private bool IsPendingWithoutReceipt => Status == PaymentStatusEnum.Pending &&
        CodeUrl == null && PrepayId == null && TradeNo == null && TransactionId == null;

    private bool AwaitingDispatch => Cancellation == null && Dispatch != null && IsPendingWithoutReceipt;

    internal bool CanRequestCancellation(PaymentQueryResult query) =>
        IsOpen && query.CanCancel &&
        (query.Status == PaymentStatusEnum.Pending || query.Status == PaymentStatusEnum.Paying) &&
        (!query.ConfirmedNotDelivered || (IsPendingWithoutReceipt && query.IsPendingWithoutReceipt));

    internal void ClaimCancellation(string revision, bool revoke)
    {
        if (revision != Revision)
            throw new WriteConflictException(WriteConflictReason.RevisionChanged, "支付单已变化, 请刷新后重新核实.");
        var claim = new PaymentCancellation(revision, revoke, DateTimeOffset.UtcNow);
        if (Status == claim.Target) return;
        if (!IsOpen)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "只能关闭或撤销进行中的支付.");
        if (Cancellation != null || Dispatch?.StartedAt is { } started && PaymentDispatch.IsProtected(started))
            throw new WriteConflictException(WriteConflictReason.RevisionChanged, "渠道操作尚未确认, 请先同步原支付单.");

        // 只有尚未领取且没有渠道凭据的登记记录可以直接关闭.
        if (AwaitingDispatch && Dispatch!.StartedAt == null)
        {
            ApplyProviderStatus(claim.Target);
            return;
        }
        Cancellation = claim;
        this.MarkRevisionChanged();
    }

    internal void CompleteCancellation(PaymentCancellation claim, bool confirmed)
    {
        if (Status == claim.Target) return;
        if (Cancellation?.Revision != claim.Revision)
            throw new WriteConflictException(WriteConflictReason.RevisionChanged, "原渠道操作已失效, 请同步原支付单.");
        Cancellation = null;
        if (confirmed) ApplyProviderStatus(claim.Target);
    }

    internal void ReconcileCancellation(PaymentQueryResult query)
    {
        // 进程中断或回执丢失时, 仅凭超时不能证明原操作未生效.
        if (Cancellation is { } claim && !PaymentDispatch.IsProtected(claim.StartedAt)
            && CanRequestCancellation(query))
            Cancellation = null;
    }

    internal bool CanRecover => AwaitingDispatch && Channel == PaymentChannelEnum.Precreate &&
        AuthCodeDigest == null && ExpireAt > DateTimeOffset.UtcNow;

    // 送达未知和旧单都必须走渠道核实. 仅未领取的待发单可以凭同一版本的登记记录关闭.
    internal bool CloseIfExpiredBeforeDispatch()
    {
        if (!IsExpired || !AwaitingDispatch || Dispatch is not { StartedAt: null }) return false;
        MarkClosed();
        return true;
    }

    internal CreatePaymentRequest OriginalRequest() => new()
    {
        RequestNo = RequestNo, Amount = Amount, Subject = Subject, BusinessOrderId = BusinessOrderId,
        Provider = Provider, Channel = Channel,
    };

    internal CreatePaymentResult Result() => new(this, new PaymentPrepayResult
    {
        OutTradeNo = ClientSn,
        PrepayId = PrepayId,
        TradeNo = PrepayTradeNo,
        CodeUrl = CodeUrl,
    });

    public void MarkPaying(string? prepayId, string? tradeNo = null, string? codeUrl = null)
    {
        // 渠道成功通知可能早于预支付响应. 保留原凭证, 只推进未决状态.
        if (Status == PaymentStatusEnum.Pending) Status = PaymentStatusEnum.Paying;
        Dispatch = null;
        PrepayId ??= prepayId;
        PrepayTradeNo ??= tradeNo;
        TradeNo ??= tradeNo;
        CodeUrl ??= codeUrl;
    }

    public void MarkSucceeded(string? transactionId, string? tradeNo = null)
    {
        Cancellation = null;
        if (Status == PaymentStatusEnum.Succeeded) return;
        if (Status == PaymentStatusEnum.ReviewRequired)
        {
            TransactionId ??= transactionId;
            return;
        }
        if (!IsOpen)
        {
            ReviewReason = Status.Name;
            ReviewStartedAt = DateTimeOffset.UtcNow;
            TransactionId = transactionId;
            TradeNo = tradeNo ?? TradeNo;
            Status = PaymentStatusEnum.ReviewRequired;
            this.AddDomainEvent(new PaymentReviewRequiredEvent(ClientSn, BusinessOrderId));
            return;
        }
        Complete(transactionId, tradeNo);
    }

    internal void ConfirmReview(PaymentQueryResult result)
    {
        if (Status != PaymentStatusEnum.ReviewRequired || result.ConfirmedNotDelivered || result.Status != PaymentStatusEnum.Succeeded
            || string.IsNullOrWhiteSpace(result.TransactionId)
            || (TransactionId is not null && result.TransactionId != TransactionId))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "渠道尚未确认同一笔扣款, 请核对交易单号.");
        ReviewConfirmedAt = DateTimeOffset.UtcNow;
        Complete(result.TransactionId, result.TradeNo);
    }

    private void Complete(string? transactionId, string? tradeNo)
    {
        Dispatch = null;
        Status = PaymentStatusEnum.Succeeded;
        TransactionId = transactionId;
        TradeNo = tradeNo ?? TradeNo;
        PaidAt = DateTimeOffset.UtcNow;
        this.AddDomainEvent(new PaymentSucceededEvent(ClientSn, BusinessOrderId, Amount, Provider));
    }

    public void MarkClosed()
    {
        if (!IsOpen) return;
        Cancellation = null;
        Dispatch = null;
        Status = PaymentStatusEnum.Closed;
    }

    public void ApplyProviderStatus(PaymentStatusEnum status, string? transactionId = null, string? tradeNo = null)
    {
        // 即使还在等待最终结果, 已取得渠道流水也不能再次下单.
        if (status != PaymentStatusEnum.Pending || transactionId != null || tradeNo != null) Dispatch = null;
        if (status == PaymentStatusEnum.Succeeded)
            MarkSucceeded(transactionId, tradeNo);
        else if (IsOpen && (status == PaymentStatusEnum.Failed || status == PaymentStatusEnum.Closed || status == PaymentStatusEnum.Revoked))
        {
            Cancellation = null;
            Status = status;
        }
        else if (status == PaymentStatusEnum.Paying && Status == PaymentStatusEnum.Pending)
        {
            Status = PaymentStatusEnum.Paying;
            TradeNo ??= tradeNo;
        }
    }

    internal void RequireRefundAmount(decimal amount)
    {
        if (Status != PaymentStatusEnum.Succeeded)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "仅已成功支付的订单可退款.");
        if (amount <= 0 || amount > Amount)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "退款金额必须为正数且不能超过支付金额.");
        if (amount > RemainingRefundableAmount)
            throw new BusinessException(GeexExceptionType.Conflict, message: "剩余可退金额不足, 请刷新后重新填写.");
    }

    internal void ReserveRefund(decimal amount)
    {
        RequireRefundAmount(amount);
        ReservedRefundAmount += amount;
    }

    internal void FinishRefund(decimal amount, bool succeeded)
    {
        if (amount <= 0 || amount > ReservedRefundAmount)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "退款占额不足, 请核对退款记录.");
        ReservedRefundAmount -= amount;
        if (succeeded) RefundedAmount += amount;
    }
}
