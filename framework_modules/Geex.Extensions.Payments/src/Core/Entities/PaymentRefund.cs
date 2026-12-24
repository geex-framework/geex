using Geex.Extensions.Payments.Events;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using Geex.Storage;
using MongoDB.Entities;

namespace Geex.Extensions.Payments.Core.Entities;

public partial class PaymentRefund : Entity<PaymentRefund>, ITenantFilteredEntity, IPaymentRefund, IRevisioned
{
    [Obsolete("for internal use only.", false)]
    internal PaymentRefund() { }

    internal PaymentRefund(Payment payment, CreatePaymentRefundRequest request, IUnitOfWork uow)
    {
        payment.ReserveRefund(request.Amount);
        Dispatch = new PaymentDispatch();
        BusinessRequestId = request.BusinessRequestId;
        PaymentId = payment.Id;
        ClientSn = payment.ClientSn;
        RefundRequestNo = request.RefundRequestNo;
        Amount = request.Amount;
        Status = PaymentRefundStatusEnum.Processing;
        uow.Attach(this);
    }

    public string PaymentId { get; private set; } = string.Empty;
    public string ClientSn { get; private set; } = string.Empty;
    public string RefundRequestNo { get; private set; } = string.Empty;
    public decimal Amount { get; private set; }
    public PaymentRefundStatusEnum Status { get; private set; } = PaymentRefundStatusEnum.Pending;
    public string? TradeNo { get; private set; }
    public string? RefundTradeNo { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string TenantCode { get; set; } = string.Empty;
    public string Revision { get; set => field = value ?? ""; } = "";
    internal bool IsOpen => Status == PaymentRefundStatusEnum.Pending || Status == PaymentRefundStatusEnum.Processing;

    internal void EnsureSameAttempt(CreatePaymentRefundRequest request)
    {
        if (request.ClientSn != ClientSn || request.Amount != Amount ||
            BusinessRequestId != null && request.BusinessRequestId != BusinessRequestId)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "退款请求号已用于其他退款参数.");
    }

    internal CreatePaymentRefundRequest OriginalRequest(Payment payment)
    {
        if (payment.Id != PaymentId || payment.ClientSn != ClientSn || payment.Status != PaymentStatusEnum.Succeeded ||
            Amount <= 0 || payment.ReservedRefundAmount < Amount)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "原支付或占额与退款记录不匹配, 请核实原交易.");
        return new CreatePaymentRefundRequest
        {
            ClientSn = ClientSn, Revision = payment.Revision ?? "", RefundRequestNo = RefundRequestNo,
            Amount = Amount, BusinessRequestId = BusinessRequestId,
        };
    }

    internal void ApplyProviderStatus(Payment payment, PaymentRefundStatusEnum status, string? refundTradeNo, string? tradeNo = null)
    {
        if (!IsOpen) return;
        if (payment.Id != PaymentId)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "退款单对应的支付记录不匹配.");
        if (status == PaymentRefundStatusEnum.Pending || status == PaymentRefundStatusEnum.Processing)
        {
            if (status == PaymentRefundStatusEnum.Processing) Status = status;
            TradeNo ??= tradeNo;
            RefundTradeNo ??= refundTradeNo;
            if (RefundTradeNo != null) Dispatch = null;
            return;
        }
        if (status != PaymentRefundStatusEnum.Succeeded && status != PaymentRefundStatusEnum.Failed) return;

        var succeeded = status == PaymentRefundStatusEnum.Succeeded;
        payment.FinishRefund(Amount, succeeded);
        Dispatch = null;
        Status = status;
        RefundTradeNo = refundTradeNo ?? RefundTradeNo;
        TradeNo = tradeNo ?? TradeNo;
        FinishedAt = DateTimeOffset.UtcNow;
        if (succeeded)
            this.AddDomainEvent(new PaymentRefundSucceededEvent(ClientSn, RefundRequestNo, Amount));
        else
            this.AddDomainEvent(new PaymentRefundFailedEvent(ClientSn, RefundRequestNo, Amount));
    }
}
