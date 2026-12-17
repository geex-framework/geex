using System.Globalization;

namespace Geex.Extensions.Payments.Core.Providers.Shouqianba;

public class ShouqianbaCredentials
{
    public string TerminalSn { get; init; } = string.Empty;
    public string TerminalKey { get; init; } = string.Empty;
}

internal static class ShouqianbaAmount
{
    public static void Validate(decimal amount)
    {
        // total_amount 和 refund_amount 均为最多 10 位的整数分. 先限制范围, 避免换算时溢出.
        if (amount is <= 0m or > 99_999_999.99m || !decimal.IsInteger(amount * 100m))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "收钱吧金额须为正数, 精确到分且不超过 99999999.99 元.");
    }

    public static string ToFen(decimal amount)
    {
        Validate(amount);
        return decimal.ToInt64(amount * 100m).ToString(CultureInfo.InvariantCulture);
    }

    public static decimal FromFen(string? fen)
        => decimal.TryParse(fen, out var value) ? value / 100m : 0m;
}

internal static class ShouqianbaOrderStatusMapper
{
    public static PaymentStatusEnum MapPaymentStatus(string? orderStatus)
        => orderStatus switch
        {
            "PAID" => PaymentStatusEnum.Succeeded,
            "PAY_CANCELED" => PaymentStatusEnum.Closed,
            "REFUNDED" => PaymentStatusEnum.Succeeded,
            "PARTIAL_REFUNDED" => PaymentStatusEnum.Succeeded,
            "CANCELED" => PaymentStatusEnum.Revoked,
            "PAY_ERROR" => PaymentStatusEnum.Failed,
            "CREATED" => PaymentStatusEnum.Paying,
            _ => PaymentStatusEnum.Paying,
        };

    public static PaymentRefundStatusEnum MapRefundStatus(string? resultCode)
        => resultCode switch
        {
            "REFUND_SUCCESS" => PaymentRefundStatusEnum.Succeeded,
            "REFUND_FAIL" or "FAIL_CANCELED" or "ABORTED" => PaymentRefundStatusEnum.Failed,
            // REFUND_ERROR 未确认渠道结果, 与处理中一样保留占额.
            _ => PaymentRefundStatusEnum.Processing,
        };
}
