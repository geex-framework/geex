using Geex.Extensions.Payments.Events;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using Geex.Storage;
using HotChocolate.Types;
using MongoDB.Bson.Serialization;
using MongoDB.Entities;

namespace Geex.Extensions.Payments.Core.Entities;

public partial class PaymentRefund : Entity<PaymentRefund>, ITenantFilteredEntity, IPaymentRefund
{
    [Obsolete("for internal use only.", false)]
    internal PaymentRefund()
    {
    }

    public PaymentRefund(Payment payment, CreatePaymentRefundRequest request, string refundRequestNo, IUnitOfWork? uow = null)
    {
        uow?.Attach(this);
        PaymentId = payment.Id;
        ClientSn = payment.ClientSn;
        RefundRequestNo = refundRequestNo;
        Amount = request.Amount;
        Status = PaymentRefundStatusEnum.Pending;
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

    [HotChocolate.GraphQLIgnore, System.Text.Json.Serialization.JsonIgnore]
    public string? SubmissionFingerprint { get; private set; }
    [HotChocolate.GraphQLIgnore, System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? NextSubmissionOn { get; private set; }
    [HotChocolate.GraphQLIgnore, System.Text.Json.Serialization.JsonIgnore]
    public int SubmissionAttempts { get; private set; }

    internal void RecordAttempt(string fingerprint, DateTimeOffset now)
    {
        if (Status != PaymentRefundStatusEnum.Pending || SubmissionFingerprint != null && SubmissionFingerprint != fingerprint)
            throw new InvalidOperationException("Refund no longer matches the prepared submission.");
        SubmissionFingerprint = fingerprint;
        // 同一退款单至少间隔一分钟. 持续未送达时逐次延长到一小时.
        NextSubmissionOn = now.AddMinutes(Math.Min(60, 1 << Math.Min(SubmissionAttempts, 6)));
        SubmissionAttempts++;
    }

    public void MarkProcessing()
    {
        if (Status != PaymentRefundStatusEnum.Pending)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: $"Cannot mark processing from status {Status.Name}.");
        Status = PaymentRefundStatusEnum.Processing;
    }

    public void MarkSucceeded(string? refundTradeNo, string? tradeNo = null)
    {
        if (Status == PaymentRefundStatusEnum.Succeeded)
            return;
        if (Status == PaymentRefundStatusEnum.Rejected)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "A rejected request cannot complete.");
        Status = PaymentRefundStatusEnum.Succeeded;
        RefundTradeNo = refundTradeNo;
        TradeNo = tradeNo;
        FinishedAt = DateTimeOffset.UtcNow;
        NotifyStatusChanged();
        this.AddDomainEvent(new PaymentRefundSucceededEvent(ClientSn, RefundRequestNo, Amount));
    }

    internal void Reject()
    {
        if (Status != PaymentRefundStatusEnum.Pending)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Only a pending refund can be rejected.");
        Status = PaymentRefundStatusEnum.Rejected;
        FinishedAt = DateTimeOffset.UtcNow;
    }

    public void MarkFailed()
    {
        if (Status == PaymentRefundStatusEnum.Succeeded)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Cannot mark failed on succeeded refund.");
        ApplyProviderStatus(PaymentRefundStatusEnum.Failed);
    }

    public void ApplyProviderStatus(PaymentRefundStatusEnum status, string? refundTradeNo = null, string? tradeNo = null)
    {
        if (Status == status || Status == PaymentRefundStatusEnum.Succeeded || Status == PaymentRefundStatusEnum.Rejected ||
            Status == PaymentRefundStatusEnum.Closed) return;
        if (status == PaymentRefundStatusEnum.Succeeded)
        {
            MarkSucceeded(refundTradeNo ?? RefundTradeNo, tradeNo ?? TradeNo);
            return;
        }
        if (status == PaymentRefundStatusEnum.Pending) return;
        if (status == PaymentRefundStatusEnum.Processing && Status != PaymentRefundStatusEnum.Pending) return;
        if (status == PaymentRefundStatusEnum.Rejected) throw new InvalidOperationException("Use the refund refusal transaction.");
        RefundTradeNo = refundTradeNo ?? RefundTradeNo;
        TradeNo = tradeNo ?? TradeNo;
        Status = status;
        if (status == PaymentRefundStatusEnum.Closed) FinishedAt = DateTimeOffset.UtcNow;
        if (status != PaymentRefundStatusEnum.Processing) NotifyStatusChanged();
    }

    private void NotifyStatusChanged()
    {
        if (Uow?.DbContext is { SupportTransaction: true } db) db.RequireDomainEventSuccess = true;
        AddDomainEvent(new PaymentRefundStatusChangedEvent(ClientSn, RefundRequestNo, Amount, Status, FinishedAt));
    }

    public class PaymentRefundBsonConfig : BsonConfig<PaymentRefund>
    {
        protected override void Map(BsonClassMap<PaymentRefund> map, BsonIndexConfig<PaymentRefund> indexConfig)
        {
            map.Inherit<IPaymentRefund>();
            map.AutoMap();
            indexConfig.MapEntityDefaultIndex();
            indexConfig.MapIndex(x => x.Ascending(y => y.RefundRequestNo), options =>
            {
                options.Unique = true;
                options.Background = true;
            });
        }
    }

    public class PaymentRefundGqlConfig : GqlConfig.Object<PaymentRefund>
    {
        protected override void Configure(IObjectTypeDescriptor<PaymentRefund> descriptor)
        {
            descriptor.Implements<InterfaceType<IPaymentRefund>>();
            descriptor.BindFieldsImplicitly();
            descriptor.ConfigEntity();
        }
    }
}
