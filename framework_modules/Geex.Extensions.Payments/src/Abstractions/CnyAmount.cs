namespace Geex.Extensions.Payments;

/// <summary>人民币交易金额. 渠道的分字段可以有不同的整数上限.</summary>
public static class CnyAmount
{
    public static bool IsValid(decimal yuan, long maxFen = long.MaxValue) =>
        yuan > 0 && yuan <= maxFen / 100m && yuan % 0.01m == 0;

    public static long ToFen(decimal yuan, long maxFen = long.MaxValue)
    {
        if (!IsValid(yuan, maxFen))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"金额必须为正整数分, 最高 {maxFen / 100m:0.00} 元.");
        return checked((long)(yuan * 100m));
    }
}
