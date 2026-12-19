using Geex.Extensions.Payments.Core.Providers.Shouqianba;

namespace Geex.Extensions.Payments;

public class PaymentProviderEnum : Enumeration<PaymentProviderEnum>
{
    public static PaymentProviderEnum Virtual { get; } = FromValue(nameof(Virtual));
    public static PaymentProviderEnum Shouqianba { get; } = FromValue(nameof(Shouqianba));

    /// <summary>检查新支付或退款金额能否按渠道格式表示. 不发起交易或预留额度.</summary>
    public void ValidateChannelAmount(decimal amount)
    {
        if (this == Shouqianba) ShouqianbaAmount.Validate(amount);
    }
}
