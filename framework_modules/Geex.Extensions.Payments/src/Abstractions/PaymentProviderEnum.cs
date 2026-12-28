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

    /// <summary>退款回执须能同时核对原支付总额和本次退款额.</summary>
    public void ValidateRefundAmounts(decimal paymentAmount, decimal refundAmount)
    {
        try { ValidateChannelAmount(paymentAmount); }
        catch (BusinessException error) when (error.ExceptionCode == GeexExceptionType.ValidationFailed.Value)
        {
            throw new BusinessException(GeexExceptionType.ValidationFailed, error,
                message: $"原支付金额无法核对, 请先核实渠道实收. {error.Message}");
        }
        ValidateChannelAmount(refundAmount);
    }
}
