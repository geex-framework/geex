using System.Security.Cryptography;
using System.Text;
using Geex.Extensions.Payments.Core.Providers.Wechat;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public class WechatPayCryptoTests
{
    [Fact]
    public void ToFen_ConvertsOrderAmount()
    {
        WechatPayCrypto.ToFen(0.01m).ShouldBe(1);
        WechatPayCrypto.ToFen(1m).ShouldBe(100);
        WechatPayCrypto.ToFen(0.290m).ShouldBe(29);
        WechatPayCrypto.ToFen(21474836.47m).ShouldBe(int.MaxValue);
    }

    [Fact]
    public void ToFen_never_rounds_a_payment_or_refund()
    {
        foreach (var invalid in new[] { -1m, 0m, 0.004m, 1.235m, 21474836.48m, decimal.MaxValue })
            Should.Throw<BusinessException>(() => WechatPayCrypto.ToFen(invalid));
    }

    [Fact]
    public void SignAndVerify_RoundTrip()
    {
        using var rsa = RSA.Create(2048);
        var message = WechatPayCrypto.NotifyMessage("1710000000", "nonce", "{\"id\":\"1\"}");
        var signature = WechatPayCrypto.Sign(rsa, message);
        WechatPayCrypto.Verify(rsa, message, signature).ShouldBeTrue();
        WechatPayCrypto.Verify(rsa, message + "x", signature).ShouldBeFalse();
    }

    [Fact]
    public void Decrypt_RoundTrip()
    {
        var key = new string('k', 32);
        var nonce = "0123456789ab";
        var associated = "transaction";
        var plain = "{\"out_trade_no\":\"PAY1\",\"amount\":{\"total\":1}}";
        var packed = Encrypt(key, nonce, associated, plain);
        WechatPayCrypto.Decrypt(key, nonce, packed, associated).ShouldBe(plain);
    }

    private static string Encrypt(string keyText, string nonce, string associated, string plain)
    {
        var data = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[data.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(Encoding.UTF8.GetBytes(keyText), 16);
        aes.Encrypt(Encoding.UTF8.GetBytes(nonce), data, cipher, tag, Encoding.UTF8.GetBytes(associated));
        var packed = new byte[cipher.Length + tag.Length];
        cipher.CopyTo(packed, 0);
        tag.CopyTo(packed, cipher.Length);
        return Convert.ToBase64String(packed);
    }
}
