using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geex.Extensions.Payments.Core.Providers.Shouqianba;

public class ShouqianbaApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _httpClient;
    private readonly PaymentsModuleOptions _options;

    public ShouqianbaApiClient(HttpClient httpClient, PaymentsModuleOptions options)
    {
        _httpClient = httpClient;
        _options = options;
        if (_httpClient.BaseAddress is null)
            _httpClient.BaseAddress = new Uri(_options.ApiDomain.TrimEnd('/') + "/");
    }

    public async Task<ShouqianbaBizResponse<TData>> PostAsync<TData>(string path, object body, ShouqianbaCredentials credentials, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(body, JsonOptions);
        var sign = ShouqianbaSignature.ComputeSign(json, credentials.TerminalKey);
        using var request = new HttpRequestMessage(HttpMethod.Post, path.TrimStart('/'));
        request.Headers.Authorization = new AuthenticationHeaderValue(credentials.TerminalSn, sign);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        var envelope = JsonSerializer.Deserialize<Envelope<TData>>(responseBody, JsonOptions);
        if (envelope?.ResultCode != "200" || envelope.BizResponse == null)
            throw new BusinessException(GeexExceptionType.ExternalError, message: "收钱吧未返回有效业务回执, 请查询渠道结果.");
        var result = envelope.BizResponse;
        result.RawBody = responseBody;
        return result;
    }

    private sealed record Envelope<TData>(string ResultCode, ShouqianbaBizResponse<TData>? BizResponse);
}

public class ShouqianbaBizResponse<TData>
{
    public string ResultCode { get; set; } = string.Empty;
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    [JsonPropertyName("data")] public TData? BizResponse { get; set; }
    [JsonIgnore] public string? RawBody { get; set; }
}

public class ShouqianbaPaymentData
{
    public string? Sn { get; set; }
    public string? ClientSn { get; set; }
    public string? TradeNo { get; set; }
    public string? Status { get; set; }
    public string? OrderStatus { get; set; }
    public string? QrCode { get; set; }
    public string? TotalAmount { get; set; }
    public string? NetAmount { get; set; }
}

public class ShouqianbaRefundData
{
    public string? Status { get; set; }
    public string? OrderStatus { get; set; }
    public string? RefundRequestNo { get; set; }
    public string? Sn { get; set; }
    public string? ClientSn { get; set; }
    public string? TradeNo { get; set; }
    public string? RefundAmount { get; set; }
    public string? SettlementAmount { get; set; }
    public string? NetAmount { get; set; }
}

public class ShouqianbaNotifyPayload
{
    public string? Sn { get; set; }
    public string? ClientSn { get; set; }
    public string? TradeNo { get; set; }
    public string? Status { get; set; }
    public string? OrderStatus { get; set; }
    public string? RefundRequestNo { get; set; }
    public string? RefundAmount { get; set; }
}
