using Geex.Extensions.Payments.Events;
using MediatX;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using Geex.Storage;
using HotChocolate.Types;
using MongoDB.Bson.Serialization;
using MongoDB.Entities;
using MongoDB.Driver;

namespace Geex.Extensions.Payments.Core.Entities;

public partial class Payment : Entity<Payment>, ITenantFilteredEntity, IPayment
{
    [Obsolete("for internal use only.", false)]
    internal Payment()
    {
    }

    public Payment(CreatePaymentRequest request, string clientSn, PaymentsModuleOptions options, IUnitOfWork? uow = null)
    {
        uow?.Attach(this);
        ClientSn = clientSn;
        BusinessOrderId = request.BusinessOrderId;
        Provider = request.Provider ?? (options.UseVirtualTransaction ? PaymentProviderEnum.Virtual : PaymentProviderEnum.Wechat);
        Channel = request.Channel;
        Status = PaymentStatusEnum.Pending;
        Amount = request.Amount;
        RefundedAmount = 0;
        Currency = options.DefaultCurrency;
        Subject = request.Subject;
        ExpireAt = options.PaymentExpireMinutes <= 0
            ? DateTimeOffset.UtcNow.AddSeconds(-1)
            : DateTimeOffset.UtcNow.AddMinutes(options.PaymentExpireMinutes);
    }

    public string ClientSn { get; private set; } = string.Empty;
    public string? BusinessOrderId { get; private set; }
    public PaymentProviderEnum Provider { get; private set; } = PaymentProviderEnum.Virtual;
    public PaymentChannelEnum Channel { get; private set; } = PaymentChannelEnum.Precreate;
    public PaymentStatusEnum Status { get; private set; } = PaymentStatusEnum.Pending;
    public decimal Amount { get; private set; }
    public decimal RefundedAmount { get; private set; }
    public string Currency { get; private set; } = "CNY";
    public string Subject { get; private set; } = string.Empty;
    public string? PrepayId { get; private set; }
    public string? TradeNo { get; private set; }
    public string? TransactionId { get; private set; }
    public DateTimeOffset? PaidAt { get; private set; }
    public DateTimeOffset? ExpireAt { get; private set; }
    public string TenantCode { get; set; } = string.Empty;

    public decimal RemainingRefundableAmount => Amount - RefundedAmount;

    public void MarkPaying(string? prepayId, string? tradeNo = null)
    {
        if (Status != PaymentStatusEnum.Pending)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: $"Cannot mark paying from status {Status.Name}.");
        Status = PaymentStatusEnum.Paying;
        PrepayId = prepayId;
        TradeNo = tradeNo;
    }

    public void MarkSucceeded(string? transactionId, string? tradeNo = null)
    {
        if (Status == PaymentStatusEnum.Succeeded)
            return;
        if (Status != PaymentStatusEnum.Pending && Status != PaymentStatusEnum.Paying && Status != PaymentStatusEnum.Closed)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: $"Cannot mark succeeded from status {Status.Name}.");
        Status = PaymentStatusEnum.Succeeded;
        TransactionId = transactionId;
        TradeNo = tradeNo ?? TradeNo;
        PaidAt = DateTimeOffset.UtcNow;
        PublishOrderEvent(new PaymentSucceededEvent(ClientSn, BusinessOrderId, Amount, Provider));
    }

    private void PublishOrderEvent(IEvent notification)
    {
        if (!string.IsNullOrEmpty(BusinessOrderId) && Uow?.DbContext is { SupportTransaction: true } db)
            db.RequireDomainEventSuccess = true;
        AddDomainEvent(notification);
    }

    public void MarkFailed()
    {
        EnsureNotUnderReview();
        if (Status == PaymentStatusEnum.Succeeded)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Cannot mark failed on succeeded payment.");
        if (Status == PaymentStatusEnum.Failed) return;
        Status = PaymentStatusEnum.Failed;
        PublishOrderEvent(new PaymentClosedEvent(ClientSn, BusinessOrderId, Status));
    }

    public void MarkClosed()
    {
        EnsureNotUnderReview();
        if (Status == PaymentStatusEnum.Closed)
            return;
        if (Status == PaymentStatusEnum.Succeeded)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Cannot close succeeded payment.");
        Status = PaymentStatusEnum.Closed;
        PublishOrderEvent(new PaymentClosedEvent(ClientSn, BusinessOrderId, Status));
    }

    public void MarkRevoked()
    {
        EnsureNotUnderReview();
        if (Status == PaymentStatusEnum.Revoked)
            return;
        if (Status == PaymentStatusEnum.Succeeded)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Cannot revoke succeeded payment.");
        Status = PaymentStatusEnum.Revoked;
        PublishOrderEvent(new PaymentClosedEvent(ClientSn, BusinessOrderId, Status));
    }

    public void ApplyRefund(decimal refundAmount)
    {
        if (refundAmount <= 0)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Refund amount must be greater than zero.");
        if (RefundedAmount + refundAmount > Amount)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Refund amount exceeds remaining refundable amount.");
        RefundedAmount += refundAmount;
    }

    internal void ReleaseRefund(decimal amount)
    {
        if (amount <= 0 || amount > RefundedAmount)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "Invalid refund release.");
        RefundedAmount -= amount;
    }

    internal void EnsureNotUnderReview()
    {
        if (Status == PaymentStatusEnum.RefundReported)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "渠道已转入退款, 请先核对原交易及退款结果.");
    }

    public void ApplyProviderStatus(PaymentStatusEnum status, string? transactionId = null, string? tradeNo = null)
    {
        // 已经确认的收款由独立退款单跟进. 待核实的交易不能被晚到的支付结果重新激活.
        if (Status == PaymentStatusEnum.Succeeded || Status == PaymentStatusEnum.RefundReported) return;
        if (status == PaymentStatusEnum.RefundReported)
        {
            Status = status;
            TransactionId = transactionId ?? TransactionId;
            TradeNo = tradeNo ?? TradeNo;
            PublishOrderEvent(new PaymentRefundReportedEvent(ClientSn, BusinessOrderId));
        }
        else if (status == PaymentStatusEnum.Succeeded)
            MarkSucceeded(transactionId, tradeNo);
        else if (status == PaymentStatusEnum.Failed)
            MarkFailed();
        else if (status == PaymentStatusEnum.Closed)
            MarkClosed();
        else if (status == PaymentStatusEnum.Revoked)
            MarkRevoked();
        else if (status == PaymentStatusEnum.Paying && Status == PaymentStatusEnum.Pending)
            MarkPaying(PrepayId, tradeNo);
    }

    public class PaymentBsonConfig : BsonConfig<Payment>
    {
        protected override void Map(BsonClassMap<Payment> map, BsonIndexConfig<Payment> indexConfig)
        {
            map.Inherit<IPayment>();
            map.AutoMap();
            indexConfig.MapEntityDefaultIndex();
            indexConfig.MapIndex(x => x.Ascending(y => y.Status).Ascending(y => y.ExpireAt).Ascending(y => y.Id),
                options => options.Unique = false);
            indexConfig.MapIndex(x => x.Ascending(y => y.ClientSn), options =>
            {
                options.Unique = true;
                options.Background = true;
            });
        }
    }

    public class PaymentGqlConfig : GqlConfig.Object<Payment>
    {
        protected override void Configure(IObjectTypeDescriptor<Payment> descriptor)
        {
            descriptor.Implements<InterfaceType<IPayment>>();
            descriptor.BindFieldsImplicitly();
            descriptor.ConfigEntity();
        }
    }
}
