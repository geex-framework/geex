namespace Geex.Extensions.Payments.Core.Entities;

internal sealed record PaymentCancellation(string Revision, bool Revoke, DateTimeOffset StartedAt)
{
    internal PaymentStatusEnum Target => Revoke ? PaymentStatusEnum.Revoked : PaymentStatusEnum.Closed;
}

// 登记事务写入待发标记. 领取和接收回执都推进原记录版本, 旧数据缺少标记时不推测可重发.
internal sealed class PaymentDispatch
{
    public DateTimeOffset? StartedAt { get; init; }
    public bool ManagedByOrder { get; init; }

    internal static bool IsProtected(DateTimeOffset startedAt) => startedAt > DateTimeOffset.UtcNow.AddMinutes(-2);

    // 超过保护期仍只允许查单. 还须渠道明确保证原号未受理且可安全再提交.
    internal bool CanClaim(bool confirmedNotDelivered) => StartedAt == null ||
        confirmedNotDelivered && !IsProtected(StartedAt.Value);

    internal bool CanRetry(PaymentQueryResult query)
        => query.ConfirmedNotDelivered && query.IsPendingWithoutReceipt && CanClaim(true);

    internal bool CanRetry(PaymentRefundResult query)
        => query.ConfirmedNotDelivered && query.Status == PaymentRefundStatusEnum.Pending &&
           query.RefundTradeNo == null && query.TradeNo == null && CanClaim(true);

    internal PaymentDispatch Claim() => new() { StartedAt = DateTimeOffset.UtcNow, ManagedByOrder = ManagedByOrder };
}
