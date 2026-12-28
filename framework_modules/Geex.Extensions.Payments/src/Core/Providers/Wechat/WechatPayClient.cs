using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Geex.Extensions.Payments.Core.Providers.Wechat;

public class WechatPayClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly PaymentsModuleOptions _options;

    private readonly WechatPayCredentialStore _store;
    private readonly bool _ownsStore;

    public WechatPayClient(HttpClient http, PaymentsModuleOptions options, WechatPayCredentialStore? store = null)
    {
        _http = http;
        _options = options;
        _store = store ?? new WechatPayCredentialStore();
        _ownsStore = store == null;
    }

    public Task<JsonDocument?> SendAsync(HttpMethod method, string canonicalUrl, string? body, CancellationToken cancellationToken)
        => SendAsync(method, canonicalUrl, body, ReadCredentials(), cancellationToken);

    internal async Task<JsonDocument?> SendAsync(HttpMethod method, string canonicalUrl, string? body,
        WechatPayCredentials credentials, CancellationToken cancellationToken)
    {
        using var request = PrepareRequest(method, canonicalUrl, body, credentials);
        return await SendAsync(request, credentials, cancellationToken);
    }

    internal HttpRequestMessage PrepareRequest(HttpMethod method, string canonicalUrl, string? body, WechatPayCredentials credentials)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var nonce = Guid.NewGuid().ToString("N");
        var message = WechatPayCrypto.SignMessage(method.Method, canonicalUrl, timestamp, nonce, body ?? "");
        var signature = _store.Sign(credentials, message);
        var authorization = $"WECHATPAY2-SHA256-RSA2048 mchid=\"{credentials.MchId}\",nonce_str=\"{nonce}\",signature=\"{signature}\",timestamp=\"{timestamp}\",serial_no=\"{credentials.MerchantSerialNumber}\"";

        var request = new HttpRequestMessage(method, canonicalUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("kufosoft-gateway/wechatpay");
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        return request;
    }

    internal async Task<JsonDocument?> SendAsync(HttpRequestMessage request, WechatPayCredentials credentials, CancellationToken cancellationToken)
    {
        using var response = await _http.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var signed = response.Headers.Contains("Wechatpay-Signature");
            if (signed) VerifyResponse(response, responseBody, credentials, _store);
            throw ReadError(response.StatusCode, responseBody, signed);
        }
        VerifyResponse(response, responseBody, credentials, _store);
        if (string.IsNullOrWhiteSpace(responseBody)) return null;
        return JsonDocument.Parse(responseBody);
    }

    public static void VerifyResponse(HttpResponseMessage response, string responseBody, WechatPayCredentials credentials)
    {
        using var store = new WechatPayCredentialStore();
        VerifyResponse(response, responseBody, credentials, store);
    }

    private static void VerifyResponse(HttpResponseMessage response, string responseBody, WechatPayCredentials credentials, WechatPayCredentialStore store)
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
        if (!store.Verify(credentials, WechatPayCrypto.NotifyMessage(timestamp, nonce, responseBody), signature))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付应答验签失败");
    }

    private static string ReadHeader(HttpResponseMessage response, string name)
        => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() ?? "" : "";

    public WechatPayCredentials ReadCredentials() => _store.Read(_options);

    internal bool Verify(WechatPayCredentials credentials, string message, string signature) =>
        _store.Verify(credentials, message, signature);

    public void Dispose()
    {
        if (_ownsStore) _store.Dispose();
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

    private static WechatPayRequestException ReadError(System.Net.HttpStatusCode status, string body, bool verified)
    {
        string? code = null, message = null;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (json.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
                if (json.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString();
            }
        }
        catch (JsonException) { }
        return new WechatPayRequestException((int)status, code, message ?? $"微信支付请求失败({(int)status})", verified);
    }
}

internal sealed class WechatPayRequestException(int httpStatus, string? code, string message, bool verified)
    : BusinessException(GeexExceptionType.OnPurpose, message: message)
{
    internal bool IsConfirmedMissing => verified && httpStatus == 404 && code == "RESOURCE_NOT_EXISTS";

    // 微信支付 4013071036. 限频/超时可能已经受理, 未知响应一律保留原号查单.
    internal bool IsRefundRefusal => (httpStatus, code) is
        (400, "PARAM_ERROR" or "INVALID_REQUEST") or (401, "SIGN_ERROR") or
        (403, "NOT_ENOUGH" or "USER_ACCOUNT_ABNORMAL") or (404, "MCH_NOT_EXISTS" or "RESOURCE_NOT_EXISTS");
}

public sealed record WechatPayCredentials(
    string MchId,
    string AppId,
    string MerchantSerialNumber,
    string PrivateKeyPem,
    string ApiV3Key,
    string PublicKeyId,
    string PublicKeyPem);
