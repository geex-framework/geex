namespace Geex.Extensions.Payments;

public class PaymentsModuleOptions : GeexModuleOptions<PaymentsModule>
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
