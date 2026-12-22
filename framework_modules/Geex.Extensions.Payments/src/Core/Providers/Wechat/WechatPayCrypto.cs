using System.Security.Cryptography;
using System.Text;

namespace Geex.Extensions.Payments.Core.Providers.Wechat;

public static class WechatPayCrypto
{
    public static int ToFen(decimal amount)
        => checked((int)Math.Round(amount * 100m, 0, MidpointRounding.AwayFromZero));

    public static string SignMessage(string method, string canonicalUrl, string timestamp, string nonce, string body)
        => $"{method}\n{canonicalUrl}\n{timestamp}\n{nonce}\n{body}\n";

    public static string NotifyMessage(string timestamp, string nonce, string body)
        => $"{timestamp}\n{nonce}\n{body}\n";

    public static string Sign(RSA privateKey, string message)
        => Convert.ToBase64String(privateKey.SignData(Encoding.UTF8.GetBytes(message), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

    public static bool Verify(RSA publicKey, string message, string signatureBase64)
    {
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureBase64);
        }
        catch (FormatException)
        {
            return false;
        }
        return publicKey.VerifyData(Encoding.UTF8.GetBytes(message), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public static string Decrypt(string apiV3Key, string nonce, string ciphertextBase64, string? associatedData)
    {
        var key = Encoding.UTF8.GetBytes(apiV3Key);
        if (key.Length != 32)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付 APIv3 密钥必须是 32 位");
        var cipher = Convert.FromBase64String(ciphertextBase64);
        if (cipher.Length <= 16)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付回调密文无效");
        var data = cipher[..^16];
        var tag = cipher[^16..];
        var plain = new byte[data.Length];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(Encoding.UTF8.GetBytes(nonce), data, tag, plain, associatedData is null ? null : Encoding.UTF8.GetBytes(associatedData));
        return Encoding.UTF8.GetString(plain);
    }

    public static RSA LoadPrivateKey(string pem)
    {
        var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        return rsa;
    }

    public static RSA LoadPublicKey(string pem)
    {
        var rsa = RSA.Create();
        if (pem.Contains("BEGIN CERTIFICATE", StringComparison.Ordinal))
        {
            rsa.ImportSubjectPublicKeyInfo(X509CertificatePem(pem), out _);
            return rsa;
        }
        rsa.ImportFromPem(pem);
        return rsa;
    }

    public static string TrimDescription(string? subject)
    {
        var text = string.IsNullOrWhiteSpace(subject) ? "Token充值" : subject.Replace("\r", " ").Replace("\n", " ").Trim();
        var utf8 = Encoding.UTF8;
        if (utf8.GetByteCount(text) <= 127) return text;
        var bytes = utf8.GetBytes(text);
        var length = 127;
        while (length > 0 && (bytes[length] & 0xC0) == 0x80) length--;
        return utf8.GetString(bytes, 0, length);
    }

    private static byte[] X509CertificatePem(string pem)
    {
        using var certificate = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(pem);
        return certificate.PublicKey.ExportSubjectPublicKeyInfo();
    }
}
