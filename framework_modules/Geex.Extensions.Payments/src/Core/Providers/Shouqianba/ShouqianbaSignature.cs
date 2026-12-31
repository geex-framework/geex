using System.Security.Cryptography;
using System.Text;

namespace Geex.Extensions.Payments.Core.Providers.Shouqianba;

internal static class ShouqianbaSignature
{
    public static string ComputeSign(string body, string key)
        => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(body + key)));

    public static RSA? OpenPublicKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var rsa = RSA.Create();
        try
        {
            if (value.TrimStart().StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal)
                || value.TrimStart().StartsWith("-----BEGIN RSA PUBLIC KEY-----", StringComparison.Ordinal))
            {
                rsa.ImportFromPem(value);
            }
            else
            {
                var bytes = Convert.FromBase64String(value);
                rsa.ImportSubjectPublicKeyInfo(bytes, out var length);
                if (length != bytes.Length) throw new FormatException();
            }
            return rsa;
        }
        catch (Exception error) when (error is FormatException or ArgumentException or CryptographicException)
        {
            rsa.Dispose();
            return null;
        }
    }

    public static bool VerifyNotification(ReadOnlySpan<byte> body, string? signature, string? publicKey)
    {
        if (string.IsNullOrWhiteSpace(signature)) return false;
        using var rsa = OpenPublicKey(publicKey);
        if (rsa is null) return false;
        try
        {
            return rsa.VerifyData(body, Convert.FromBase64String(signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception error) when (error is FormatException or CryptographicException)
        {
            return false;
        }
    }
}
