namespace Geex.Extensions.Payments;

public class PaymentStatusEnum : Enumeration<PaymentStatusEnum>
{
    public static PaymentStatusEnum Pending { get; } = FromValue(nameof(Pending));
    public static PaymentStatusEnum Paying { get; } = FromValue(nameof(Paying));
    public static PaymentStatusEnum Succeeded { get; } = FromValue(nameof(Succeeded));
    /// <summary>支付确认前渠道已转入退款, 需要核对原交易及退款结果.</summary>
    public static PaymentStatusEnum RefundReported { get; } = FromValue(nameof(RefundReported));
    public static PaymentStatusEnum Failed { get; } = FromValue(nameof(Failed));
    public static PaymentStatusEnum Closed { get; } = FromValue(nameof(Closed));
    public static PaymentStatusEnum Revoked { get; } = FromValue(nameof(Revoked));
}
