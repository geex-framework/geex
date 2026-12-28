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
    public void Refund_before_first_settlement_is_not_a_receipt_or_a_completed_refund()
    {
        var payment = new Payment(new CreatePaymentRequest { Amount = 1m, Subject = "review" },
            "PAYREVIEW", new PaymentsModuleOptions { UseVirtualTransaction = false });
        payment.MarkPaying(null);
        payment.ApplyProviderStatus(PaymentStatusEnum.RefundReported, "wx");
        payment.ApplyProviderStatus(PaymentStatusEnum.Succeeded);
        payment.ApplyProviderStatus(PaymentStatusEnum.Closed);
        payment.PaidAt.ShouldBeNull();
        payment.RefundedAmount.ShouldBe(0);
        payment.Status.ShouldBe(PaymentStatusEnum.RefundReported);
        Should.Throw<BusinessException>(payment.MarkClosed);
        Should.Throw<BusinessException>(payment.MarkRevoked);
    }

    [Fact]
    public void Settled_payment_keeps_its_original_receipt_for_normal_refund_processing()
    {
        var payment = new Payment(new CreatePaymentRequest { Amount = 1m, Subject = "paid" },
            "PAYPAID", new PaymentsModuleOptions { UseVirtualTransaction = false });
        payment.MarkSucceeded("paid");
        payment.ApplyProviderStatus(PaymentStatusEnum.RefundReported, "reported");
        payment.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        payment.TransactionId.ShouldBe("paid");
    }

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
