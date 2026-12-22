namespace Geex.Extensions.Payments.Infrastructure;

public class PaymentNotifyUrlResolver
{
    private readonly GeexCoreModuleOptions _coreOptions;
    private readonly PaymentsModuleOptions _paymentsOptions;

    public PaymentNotifyUrlResolver(GeexCoreModuleOptions coreOptions, PaymentsModuleOptions paymentsOptions)
    {
        _coreOptions = coreOptions;
        _paymentsOptions = paymentsOptions;
    }

    public string GetPaymentNotifyUrl()
        => GetPaymentNotifyUrl(PaymentProviderEnum.Shouqianba);

    public string GetRefundNotifyUrl()
        => GetRefundNotifyUrl(PaymentProviderEnum.Shouqianba);

    public string GetPaymentNotifyUrl(PaymentProviderEnum provider)
    {
        if (provider == PaymentProviderEnum.Wechat)
        {
            if (!string.IsNullOrWhiteSpace(_paymentsOptions.WechatNotifyUrl))
                return _paymentsOptions.WechatNotifyUrl.Trim();
            return $"{_coreOptions.Host.TrimEnd('/')}{_paymentsOptions.WechatNotifyPath}";
        }
        return $"{_coreOptions.Host.TrimEnd('/')}{_paymentsOptions.ShouqianbaNotifyPath}";
    }

    public string GetRefundNotifyUrl(PaymentProviderEnum provider)
    {
        if (provider == PaymentProviderEnum.Wechat)
        {
            if (!string.IsNullOrWhiteSpace(_paymentsOptions.WechatRefundNotifyUrl))
                return _paymentsOptions.WechatRefundNotifyUrl.Trim();
            if (!string.IsNullOrWhiteSpace(_paymentsOptions.WechatNotifyUrl))
                return _paymentsOptions.WechatNotifyUrl.Trim().TrimEnd('/') + "/refund";
            return $"{_coreOptions.Host.TrimEnd('/')}{_paymentsOptions.WechatRefundNotifyPath}";
        }
        return $"{_coreOptions.Host.TrimEnd('/')}{_paymentsOptions.ShouqianbaRefundNotifyPath}";
    }
}
