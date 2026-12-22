namespace Geex.Extensions.Payments;

public class PaymentRefundStatusEnum : Enumeration<PaymentRefundStatusEnum>
{
    public static PaymentRefundStatusEnum Pending { get; } = FromValue(nameof(Pending));
    public static PaymentRefundStatusEnum Processing { get; } = FromValue(nameof(Processing));
    public static PaymentRefundStatusEnum Succeeded { get; } = FromValue(nameof(Succeeded));
    public static PaymentRefundStatusEnum Rejected { get; } = FromValue(nameof(Rejected));
    public static PaymentRefundStatusEnum Abnormal { get; } = FromValue(nameof(Abnormal));
    public static PaymentRefundStatusEnum Closed { get; } = FromValue(nameof(Closed));
    public static PaymentRefundStatusEnum Failed { get; } = FromValue(nameof(Failed));
}
