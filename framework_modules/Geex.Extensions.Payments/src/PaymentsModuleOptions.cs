namespace Geex.Extensions.Payments;

// V11 GeexModuleOptions 已改为非泛型基类（模块泛型参数由 GeexModule<TModule, TModuleOptions> 承担）。
public class PaymentsModuleOptions : GeexModuleOptions
{
    public string ApiDomain { get; set; } = "https://api.shouqianba.com";
    public string ShouqianbaNotifyPath { get; set; } = "/payments/notify/shouqianba";
    public string ShouqianbaRefundNotifyPath { get; set; } = "/payments/notify/shouqianba/refund";
    public string DefaultCurrency { get; set; } = "CNY";
    public int PaymentExpireMinutes { get; set; } = 30;
    public bool UseVirtualTransaction { get; set; }
    public bool VirtualTransactionSimulateCallbacks { get; set; } = true;
    public int VirtualTransactionCallbackDelaySeconds { get; set; } = 1;
    public string WechatNotifyPath { get; set; } = "/payments/notify/wechat";
    public string WechatRefundNotifyPath { get; set; } = "/payments/notify/wechat/refund";
    public string? WechatNotifyUrl { get; set; }
    public string? WechatRefundNotifyUrl { get; set; }
    public string? WechatMchId { get; set; }
    public string? WechatAppId { get; set; }
    public string? WechatMerchantSerialNumber { get; set; }
    public string? WechatPrivateKeyPath { get; set; }
    public string? WechatApiV3Key { get; set; }
    public string? WechatPublicKeyId { get; set; }
    public string? WechatPublicKeyPath { get; set; }
}
