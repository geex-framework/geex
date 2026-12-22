using System.Security.Cryptography;
using System.Text;

namespace Geex.Extensions.Payments.Core.Providers.Wechat;

/// <summary>按宿主共享当前商户配置. 文件或选项变化后原子替换, 请求从构造报文到验签始终使用同一份快照.</summary>
public sealed class WechatPayCredentialStore : IDisposable
{
    private readonly object _gate = new();
    private Configuration? _version;
    private WechatPayCredentials? _current;
    private RSA? _signing;
    private RSA? _verification;

    private sealed record FileVersion(string Path, long Length, DateTime LastWrite);
    private sealed record Configuration(string Merchant, string App, string Serial, string ApiKey,
        string PublicKeyId, FileVersion PrivateKey, FileVersion PublicKey);

    private static FileVersion Inspect(string path)
    {
        var file = new FileInfo(WechatPayClient.ResolvePath(path));
        if (!file.Exists) throw new BusinessException(GeexExceptionType.OnPurpose, message: $"微信支付密钥文件不存在: {path}");
        return new FileVersion(file.FullName, file.Length, file.LastWriteTimeUtc);
    }

    internal WechatPayCredentials Read(PaymentsModuleOptions options)
    {
        lock (_gate)
        {
            var version = new Configuration(
                Require(options.WechatMchId, "WECHAT_PAY_MCH_ID"),
                Require(options.WechatAppId, "WECHAT_PAY_APP_ID"),
                Require(options.WechatMerchantSerialNumber, "WECHAT_PAY_MERCHANT_SERIAL"),
                Require(options.WechatApiV3Key, "WECHAT_PAY_API_V3_KEY"),
                Require(options.WechatPublicKeyId, "WECHAT_PAY_PUBLIC_KEY_ID"),
                Inspect(Require(options.WechatPrivateKeyPath, "WECHAT_PAY_PRIVATE_KEY_PATH")),
                Inspect(Require(options.WechatPublicKeyPath, "WECHAT_PAY_PUBLIC_KEY_PATH")));
            if (_version == version && _current != null) return _current;
            if (Encoding.UTF8.GetByteCount(version.ApiKey) != 32)
                throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付 APIv3 密钥必须是 32 位");
            var next = new WechatPayCredentials(version.Merchant, version.App, version.Serial,
                File.ReadAllText(version.PrivateKey.Path), version.ApiKey, version.PublicKeyId, File.ReadAllText(version.PublicKey.Path));
            var signing = WechatPayCrypto.LoadPrivateKey(next.PrivateKeyPem);
            RSA verification;
            try { verification = WechatPayCrypto.LoadPublicKey(next.PublicKeyPem); }
            catch { signing.Dispose(); throw; }

            _signing?.Dispose();
            _verification?.Dispose();
            _signing = signing;
            _verification = verification;
            _version = version;
            return _current = next;
        }
    }

    internal string Sign(WechatPayCredentials credentials, string message)
    {
        lock (_gate)
        {
            if (ReferenceEquals(credentials, _current)) return WechatPayCrypto.Sign(_signing!, message);
        }
        using var key = WechatPayCrypto.LoadPrivateKey(credentials.PrivateKeyPem);
        return WechatPayCrypto.Sign(key, message);
    }

    internal bool Verify(WechatPayCredentials credentials, string message, string signature)
    {
        lock (_gate)
        {
            if (ReferenceEquals(credentials, _current)) return WechatPayCrypto.Verify(_verification!, message, signature);
        }
        // 请求发出后发生轮换, 仍用请求开始时的配置完成验证.
        using var key = WechatPayCrypto.LoadPublicKey(credentials.PublicKeyPem);
        return WechatPayCrypto.Verify(key, message, signature);
    }

    private static string Require(string? value, string name) => string.IsNullOrWhiteSpace(value)
        ? throw new BusinessException(GeexExceptionType.OnPurpose, message: $"微信支付配置 {name} 未填写")
        : value.Trim();

    public void Dispose()
    {
        lock (_gate)
        {
            _current = null;
            _version = null;
            _signing?.Dispose();
            _verification?.Dispose();
        }
    }
}
