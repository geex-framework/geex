using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Geex.Extensions.Payments.Core.Providers.Wechat;

public class WechatPayClient
{
    private readonly HttpClient _http;
    private readonly PaymentsModuleOptions _options;

    public WechatPayClient(HttpClient http, PaymentsModuleOptions options)
    {
        _http = http;
        _options = options;
    }

    public async Task<JsonDocument?> SendAsync(HttpMethod method, string canonicalUrl, string? body, CancellationToken cancellationToken)
    {
        var credentials = ReadCredentials();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var nonce = Guid.NewGuid().ToString("N");
        var message = WechatPayCrypto.SignMessage(method.Method, canonicalUrl, timestamp, nonce, body ?? "");
        using var privateKey = WechatPayCrypto.LoadPrivateKey(credentials.PrivateKeyPem);
        var signature = WechatPayCrypto.Sign(privateKey, message);
        var authorization = $"WECHATPAY2-SHA256-RSA2048 mchid=\"{credentials.MchId}\",nonce_str=\"{nonce}\",signature=\"{signature}\",timestamp=\"{timestamp}\",serial_no=\"{credentials.MerchantSerialNumber}\"";

        using var request = new HttpRequestMessage(method, canonicalUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("kufosoft-gateway/wechatpay");
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: ReadError(responseBody) ?? $"微信支付请求失败({(int)response.StatusCode})");
        VerifyResponse(response, responseBody, credentials);
        if (string.IsNullOrWhiteSpace(responseBody)) return null;
        return JsonDocument.Parse(responseBody);
    }

    public static void VerifyResponse(HttpResponseMessage response, string responseBody, WechatPayCredentials credentials)
    {
        var serial = ReadHeader(response, "Wechatpay-Serial");
        var timestamp = ReadHeader(response, "Wechatpay-Timestamp");
        var nonce = ReadHeader(response, "Wechatpay-Nonce");
        var signature = ReadHeader(response, "Wechatpay-Signature");
        if (string.IsNullOrWhiteSpace(serial) || string.IsNullOrWhiteSpace(timestamp) || string.IsNullOrWhiteSpace(nonce) || string.IsNullOrWhiteSpace(signature))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付应答缺少签名");
        if (!string.Equals(serial, credentials.PublicKeyId, StringComparison.OrdinalIgnoreCase))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付应答公钥序列不匹配");
        if (!long.TryParse(timestamp, out var unix) || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - unix) > 300)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付应答时间无效");
        using var publicKey = WechatPayCrypto.LoadPublicKey(credentials.PublicKeyPem);
        if (!WechatPayCrypto.Verify(publicKey, WechatPayCrypto.NotifyMessage(timestamp, nonce, responseBody), signature))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付应答验签失败");
    }

    private static string ReadHeader(HttpResponseMessage response, string name)
        => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() ?? "" : "";

    public WechatPayCredentials ReadCredentials()
    {
        Require(_options.WechatMchId, "WECHAT_PAY_MCH_ID");
        Require(_options.WechatAppId, "WECHAT_PAY_APP_ID");
        Require(_options.WechatMerchantSerialNumber, "WECHAT_PAY_MERCHANT_SERIAL");
        Require(_options.WechatApiV3Key, "WECHAT_PAY_API_V3_KEY");
        Require(_options.WechatPublicKeyId, "WECHAT_PAY_PUBLIC_KEY_ID");
        var privateKeyPath = ResolvePath(Require(_options.WechatPrivateKeyPath, "WECHAT_PAY_PRIVATE_KEY_PATH"));
        var publicKeyPath = ResolvePath(Require(_options.WechatPublicKeyPath, "WECHAT_PAY_PUBLIC_KEY_PATH"));
        if (!File.Exists(privateKeyPath))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: $"商户私钥文件不存在: {privateKeyPath}");
        if (!File.Exists(publicKeyPath))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: $"微信支付公钥文件不存在: {publicKeyPath}");
        if (Encoding.UTF8.GetByteCount(_options.WechatApiV3Key!) != 32)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付 APIv3 密钥必须是 32 位");
        return new WechatPayCredentials(
            _options.WechatMchId!.Trim(),
            _options.WechatAppId!.Trim(),
            _options.WechatMerchantSerialNumber!.Trim(),
            File.ReadAllText(privateKeyPath),
            _options.WechatApiV3Key!.Trim(),
            _options.WechatPublicKeyId!.Trim(),
            File.ReadAllText(publicKeyPath));
    }

    public static string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path)) return path;
        var home = Environment.GetEnvironmentVariable("GATEWAY_ENV_HOME");
        if (!string.IsNullOrWhiteSpace(home))
        {
            var combined = Path.GetFullPath(Path.Combine(home, path));
            if (File.Exists(combined)) return combined;
        }
        return Path.GetFullPath(path);
    }

    private static string Require(string? value, string name)
        => string.IsNullOrWhiteSpace(value)
            ? throw new BusinessException(GeexExceptionType.OnPurpose, message: $"微信支付配置 {name} 未填写")
            : value.Trim();

    private static string? ReadError(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.TryGetProperty("message", out var message) ? message.GetString() : null;
        }
        catch (JsonException)
        {
            return string.IsNullOrWhiteSpace(body) ? null : body;
        }
    }
}

public sealed record WechatPayCredentials(
    string MchId,
    string AppId,
    string MerchantSerialNumber,
    string PrivateKeyPem,
    string ApiV3Key,
    string PublicKeyId,
    string PublicKeyPem);
