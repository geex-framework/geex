using System.Net;
using System.Security.Cryptography;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Core.Providers.Wechat;
using Geex.Extensions.Payments.Requests;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public class WechatPaymentFixesTests
{
    [Fact]
    public void UnspecifiedProviderDefaultsToWechatWhenVirtualDisabled()
    {
        var payment = new Payment(
            new CreatePaymentRequest { Amount = 1m, Subject = "default wechat" },
            "PAYDEFAULT1",
            new PaymentsModuleOptions { UseVirtualTransaction = false });
        payment.Provider.ShouldBe(PaymentProviderEnum.Wechat);
    }

    [Fact]
    public void UnspecifiedProviderDefaultsToVirtualWhenVirtualEnabled()
    {
        var payment = new Payment(
            new CreatePaymentRequest { Amount = 1m, Subject = "default virtual" },
            "PAYDEFAULT2",
            new PaymentsModuleOptions { UseVirtualTransaction = true });
        payment.Provider.ShouldBe(PaymentProviderEnum.Virtual);
    }

    [Fact]
    public void VerifyResponse_AcceptsSignedBody()
    {
        using var rsa = RSA.Create(2048);
        var body = "{\"code_url\":\"weixin://wxpay/bizpayurl?pr=test\"}";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var nonce = "nonce1";
        var signature = WechatPayCrypto.Sign(rsa, WechatPayCrypto.NotifyMessage(timestamp, nonce, body));
        using var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.TryAddWithoutValidation("Wechatpay-Serial", "PUB_KEY_ID_TEST");
        response.Headers.TryAddWithoutValidation("Wechatpay-Timestamp", timestamp);
        response.Headers.TryAddWithoutValidation("Wechatpay-Nonce", nonce);
        response.Headers.TryAddWithoutValidation("Wechatpay-Signature", signature);

        WechatPayClient.VerifyResponse(response, body, Credentials(rsa));
    }

    [Fact]
    public void VerifyResponse_RejectsTamperedBody()
    {
        using var rsa = RSA.Create(2048);
        var body = "{\"trade_state\":\"SUCCESS\"}";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var nonce = "nonce2";
        var signature = WechatPayCrypto.Sign(rsa, WechatPayCrypto.NotifyMessage(timestamp, nonce, body));
        using var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.TryAddWithoutValidation("Wechatpay-Serial", "PUB_KEY_ID_TEST");
        response.Headers.TryAddWithoutValidation("Wechatpay-Timestamp", timestamp);
        response.Headers.TryAddWithoutValidation("Wechatpay-Nonce", nonce);
        response.Headers.TryAddWithoutValidation("Wechatpay-Signature", signature);

        Should.Throw<BusinessException>(() => WechatPayClient.VerifyResponse(response, body + "x", Credentials(rsa)));
    }

    private static WechatPayCredentials Credentials(RSA rsa)
        => new("mch", "app", "serial", "private", new string('k', 32), "PUB_KEY_ID_TEST", rsa.ExportSubjectPublicKeyInfoPem());
}
