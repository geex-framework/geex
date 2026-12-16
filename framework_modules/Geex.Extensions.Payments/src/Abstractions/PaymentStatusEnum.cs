namespace Geex.Extensions.Payments;

public class PaymentStatusEnum : Enumeration<PaymentStatusEnum>
{
    public static PaymentStatusEnum Pending { get; } = FromValue(nameof(Pending));
    public static PaymentStatusEnum Paying { get; } = FromValue(nameof(Paying));
    public static PaymentStatusEnum Succeeded { get; } = FromValue(nameof(Succeeded));
    public static PaymentStatusEnum ReviewRequired { get; } = FromValue(nameof(ReviewRequired));
    public static PaymentStatusEnum Failed { get; } = FromValue(nameof(Failed));
    public static PaymentStatusEnum Closed { get; } = FromValue(nameof(Closed));
    public static PaymentStatusEnum Revoked { get; } = FromValue(nameof(Revoked));
}
