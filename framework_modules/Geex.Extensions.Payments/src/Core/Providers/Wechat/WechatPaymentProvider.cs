using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Geex.Extensions.Payments.Infrastructure;
using Geex.Extensions.Payments.Requests;
using Geex.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using MongoDB.Entities.Exceptions;
using PaymentEntity = Geex.Extensions.Payments.Core.Entities.Payment;
using PaymentRefundEntity = Geex.Extensions.Payments.Core.Entities.PaymentRefund;

namespace Geex.Extensions.Payments.Core.Providers.Wechat;

public class WechatPaymentProvider : IPaymentProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly WechatPayClient _client;
    private readonly IUnitOfWork _uow;
    private readonly PaymentNotifyUrlResolver _notifyUrls;
    private readonly IServiceScopeFactory _scopeFactory;

    public WechatPaymentProvider(WechatPayClient client, IUnitOfWork uow, PaymentNotifyUrlResolver notifyUrls, IServiceScopeFactory scopeFactory)
    {
        _client = client;
        _uow = uow;
        _notifyUrls = notifyUrls;
        _scopeFactory = scopeFactory;
    }

    public PaymentProviderEnum Provider => PaymentProviderEnum.Wechat;

    public async Task<PaymentPrepayResult> CreatePaymentAsync(IPayment payment, PaymentChannelEnum channel, PaymentCreateContext context, CancellationToken cancellationToken = default)
    {
        if (channel != PaymentChannelEnum.Precreate)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付当前仅支持 Native 扫码(Precreate)");
        var notifyUrl = RequireHttps(context.NotifyUrl, "支付回调地址");
        var credentials = _client.ReadCredentials();
        var body = JsonSerializer.Serialize(new NativeOrder
        {
            AppId = credentials.AppId,
            MchId = credentials.MchId,
            Description = WechatPayCrypto.TrimDescription(payment.Subject),
            OutTradeNo = payment.ClientSn,
            NotifyUrl = notifyUrl,
            TimeExpire = payment.ExpireAt?.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            Amount = new AmountBody { Total = WechatPayCrypto.ToFen(payment.Amount), Currency = "CNY" },
        }, JsonOptions);
        using var response = await _client.SendAsync(HttpMethod.Post, "/v3/pay/transactions/native", body, credentials, cancellationToken);
        var codeUrl = response?.RootElement.TryGetProperty("code_url", out var value) == true ? value.GetString() : null;
        if (string.IsNullOrWhiteSpace(codeUrl))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付未返回二维码链接");
        return new PaymentPrepayResult { OutTradeNo = payment.ClientSn, CodeUrl = codeUrl, PrepayId = codeUrl };
    }

    public async Task<PaymentQueryResult> QueryPaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
    {
        var credentials = _client.ReadCredentials();
        var url = $"/v3/pay/transactions/out-trade-no/{Uri.EscapeDataString(payment.ClientSn)}?mchid={Uri.EscapeDataString(credentials.MchId)}";
        using var response = await _client.SendAsync(HttpMethod.Get, url, null, credentials, cancellationToken);
        var root = response?.RootElement ?? default;
        var status = MapTradeState(ReadString(root, "trade_state"));
        if (status == PaymentStatusEnum.Succeeded || status == PaymentStatusEnum.RefundReported)
            EnsurePaidQueryMatches(root, payment, credentials);
        return new PaymentQueryResult
        {
            Status = status,
            TransactionId = ReadString(root, "transaction_id"),
            TradeNo = ReadString(root, "transaction_id"),
        };
    }

    public Task<PaymentProviderResult> RevokePaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
        => CloseAsync(payment, cancellationToken);

    public Task<PaymentProviderResult> CancelPaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
        => CloseAsync(payment, cancellationToken);

    public async Task<PaymentRefundResult> RefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default)
    {
        using var prepared = PrepareRefund(payment, refund);
        return await prepared.SendAsync(cancellationToken);
    }

    public PaymentRefundSubmission PrepareRefund(IPayment payment, IPaymentRefund refund)
    {
        var credentials = _client.ReadCredentials();
        var (body, fingerprint) = RefundPayload(payment, refund, credentials.MchId);
        var request = _client.PrepareRequest(HttpMethod.Post, "/v3/refund/domestic/refunds", body, credentials);
        return new PaymentRefundSubmission(ct => SubmitRefundAsync(payment, refund, request, credentials, ct), fingerprint, request);
    }

    private (string Body, string Fingerprint) RefundPayload(IPayment payment, IPaymentRefund refund, string merchantId)
    {
        var notifyUrl = RequireHttps(_notifyUrls.GetRefundNotifyUrl(PaymentProviderEnum.Wechat), "退款回调地址");
        var body = JsonSerializer.Serialize(new RefundOrder
        {
            OutTradeNo = payment.ClientSn,
            OutRefundNo = refund.RefundRequestNo,
            NotifyUrl = notifyUrl,
            Amount = new RefundAmount
            {
                Refund = WechatPayCrypto.ToFen(refund.Amount),
                Total = WechatPayCrypto.ToFen(payment.Amount),
                Currency = "CNY",
            },
        }, JsonOptions);
        // 商户与请求体必须和首次申请相同. 每次发送独立签名, 不持久化凭据或授权头.
        var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(merchantId + "\n" + body)));
        return (body, fingerprint);
    }

    private async Task<PaymentRefundResult> SubmitRefundAsync(IPayment payment, IPaymentRefund refund,
        HttpRequestMessage request, WechatPayCredentials credentials, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _client.SendAsync(request, credentials, cancellationToken);
            var root = response?.RootElement ?? default;
            EnsureRefundMatches(root, payment, refund);
            // 申请响应只证明受理. 退款到账以回调或按原号查单为准.
            var status = MapRefundStatus(ReadString(root, "status"));
            return new PaymentRefundResult
            {
                Status = status == PaymentRefundStatusEnum.Succeeded ? PaymentRefundStatusEnum.Processing : status,
                Success = true,
                RefundTradeNo = ReadString(root, "refund_id"),
                TradeNo = ReadString(root, "transaction_id"),
            };
        }
        catch (WechatPayRequestException ex) when (ex.IsRefundRefusal)
        {
            return new PaymentRefundResult { Status = PaymentRefundStatusEnum.Rejected, Message = ex.Message };
        }
    }

    public async Task<PaymentRefundQueryResult> QueryRefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default)
    {
        var url = $"/v3/refund/domestic/refunds/{Uri.EscapeDataString(refund.RefundRequestNo)}";
        var credentials = _client.ReadCredentials();
        try
        {
            using var response = await _client.SendAsync(HttpMethod.Get, url, null, credentials, cancellationToken);
            var root = response?.RootElement ?? default;
            EnsureRefundMatches(root, payment, refund);
            return new PaymentRefundQueryResult
            {
                Status = MapRefundStatus(ReadString(root, "status")),
                RefundTradeNo = ReadString(root, "refund_id"),
                TradeNo = ReadString(root, "transaction_id"),
            };
        }
        catch (WechatPayRequestException ex) when (ex.IsConfirmedMissing)
        {
            return new PaymentRefundQueryResult
            {
                MissingSubmissionFingerprint = RefundPayload(payment, refund, credentials.MchId).Fingerprint,
            };
        }
    }

    public Task<PaymentCallbackResult> HandlePaymentNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default)
        => HandleNotifyAsync(request, isRefund: false, cancellationToken);

    public Task<PaymentCallbackResult> HandleRefundNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default)
        => HandleNotifyAsync(request, isRefund: true, cancellationToken);

    private async Task<PaymentProviderResult> CloseAsync(IPayment payment, CancellationToken cancellationToken)
    {
        var credentials = _client.ReadCredentials();
        var body = JsonSerializer.Serialize(new { mchid = credentials.MchId });
        var url = $"/v3/pay/transactions/out-trade-no/{Uri.EscapeDataString(payment.ClientSn)}/close";
        await _client.SendAsync(HttpMethod.Post, url, body, credentials, cancellationToken);
        return new PaymentProviderResult { Success = true, TradeNo = payment.TradeNo };
    }

    private async Task<PaymentCallbackResult> HandleNotifyAsync(HttpRequest request, bool isRefund, CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(request, cancellationToken);
        WechatPayCredentials credentials;
        try
        {
            credentials = _client.ReadCredentials();
        }
        catch (BusinessException ex)
        {
            return Fail(ex.Message);
        }
        if (!string.Equals(request.Headers["Wechatpay-Serial"].ToString(), credentials.PublicKeyId, StringComparison.OrdinalIgnoreCase))
            return Fail("微信支付公钥序列不匹配");
        var timestamp = request.Headers["Wechatpay-Timestamp"].ToString();
        var nonce = request.Headers["Wechatpay-Nonce"].ToString();
        var signature = request.Headers["Wechatpay-Signature"].ToString();
        if (!long.TryParse(timestamp, out var unix) || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - unix) > 300)
            return Fail("微信支付回调时间无效");
        if (!_client.Verify(credentials, WechatPayCrypto.NotifyMessage(timestamp, nonce, body), signature))
            return Fail("微信支付回调验签失败");

        using var envelope = JsonDocument.Parse(body);
        var resource = envelope.RootElement.GetProperty("resource");
        var plain = WechatPayCrypto.Decrypt(
            credentials.ApiV3Key,
            resource.GetProperty("nonce").GetString() ?? "",
            resource.GetProperty("ciphertext").GetString() ?? "",
            resource.TryGetProperty("associated_data", out var associated) ? associated.GetString() : null);
        using var payload = JsonDocument.Parse(plain);
        var root = payload.RootElement;
        if (!string.Equals(ReadString(root, "mchid"), credentials.MchId, StringComparison.Ordinal))
            return Fail("微信支付商户号不匹配");

        using var filterScope = _uow.As<GeexDbContext>().DisableAllDataFilters();
        if (!isRefund)
        {
            var clientSn = ReadString(root, "out_trade_no");
            var tradeStatus = MapTradeState(ReadString(root, "trade_state"));
            if (string.IsNullOrWhiteSpace(clientSn) ||
                tradeStatus != PaymentStatusEnum.Succeeded && tradeStatus != PaymentStatusEnum.RefundReported)
                return Ok();
            var payment = _uow.Query<PaymentEntity>().FirstOrDefault(x => x.ClientSn == clientSn);
            if (payment is null) return Fail("支付单不存在");
            var total = root.TryGetProperty("amount", out var amount) && amount.TryGetProperty("total", out var totalValue) ? totalValue.GetInt32() : -1;
            if (total != WechatPayCrypto.ToFen(payment.Amount)) return Fail("支付金额不一致");
            if (payment.Status == PaymentStatusEnum.Succeeded || payment.Status == PaymentStatusEnum.RefundReported) return Ok();
            await ApplyTradeWithRetryAsync(clientSn, tradeStatus, ReadString(root, "transaction_id"), cancellationToken);
            return Ok();
        }

        var refundNo = ReadString(root, "out_refund_no");
        var refundStatus = MapRefundStatus(ReadString(root, "refund_status"));
        if (string.IsNullOrWhiteSpace(refundNo) || refundStatus == PaymentRefundStatusEnum.Pending ||
            refundStatus == PaymentRefundStatusEnum.Processing)
            return Ok();
        var refund = _uow.Query<PaymentRefundEntity>().FirstOrDefault(x => x.RefundRequestNo == refundNo);
        if (refund is null) return Fail("退款单不存在");
        var refundPayment = _uow.Query<PaymentEntity>().FirstOrDefault(x => x.ClientSn == refund.ClientSn);
        if (refundPayment is null) return Fail("支付单不存在");
        try
        {
            EnsureRefundMatches(root, refundPayment, refund);
        }
        catch (BusinessException ex)
        {
            return Fail(ex.Message);
        }
        if (refund.Status == PaymentRefundStatusEnum.Succeeded) return Ok();
        await CompleteRefundWithRetryAsync(refundNo, ReadString(root, "refund_id"), refundStatus, cancellationToken);
        return Ok();
    }

    private async Task ApplyTradeWithRetryAsync(string clientSn, PaymentStatusEnum status, string? transactionId, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                using var filterScope = uow.As<GeexDbContext>().DisableAllDataFilters();
                var payment = uow.Query<PaymentEntity>().First(x => x.ClientSn == clientSn);
                payment.ApplyProviderStatus(status, transactionId);
                await uow.SaveChanges(ct);
                return;
            }
            catch (Exception ex) when (attempt < 5 && IsWriteConflict(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)), ct);
            }
        }
    }

    private async Task CompleteRefundWithRetryAsync(string refundNo, string? refundTradeNo, PaymentRefundStatusEnum status, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                using var filterScope = uow.As<GeexDbContext>().DisableAllDataFilters();
                await uow.Request(new CompletePaymentRefundRequest(refundNo, refundTradeNo, status), ct);
                await uow.SaveChanges(ct);
                return;
            }
            catch (Exception ex) when (attempt < 5 && IsWriteConflict(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)), ct);
            }
        }
    }

    private static bool IsWriteConflict(Exception? ex)
    {
        for (var cur = ex; cur is not null; cur = cur.InnerException)
        {
            if (cur is OptimisticConcurrencyException) return true;
            if (cur is MongoCommandException mce && mce.Code == 112) return true;
            if (cur.Message.Contains("WriteConflict", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string RequireHttps(string? url, string name)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0 || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: $"微信支付{name}须为完整且不带参数的公网 HTTPS 地址.");
        return url;
    }

    private static PaymentStatusEnum MapTradeState(string? state)
        => state switch
        {
            "SUCCESS" => PaymentStatusEnum.Succeeded,
            "REFUND" => PaymentStatusEnum.RefundReported,
            "CLOSED" => PaymentStatusEnum.Closed,
            "REVOKED" => PaymentStatusEnum.Revoked,
            "PAYERROR" => PaymentStatusEnum.Failed,
            _ => PaymentStatusEnum.Paying,
        };

    private static PaymentRefundStatusEnum MapRefundStatus(string? status)
        => status switch
        {
            "SUCCESS" => PaymentRefundStatusEnum.Succeeded,
            "CLOSED" => PaymentRefundStatusEnum.Closed,
            "ABNORMAL" => PaymentRefundStatusEnum.Abnormal,
            "PROCESSING" => PaymentRefundStatusEnum.Processing,
            _ => PaymentRefundStatusEnum.Pending,
        };

    private static void EnsurePaidQueryMatches(JsonElement root, IPayment payment, WechatPayCredentials credentials)
    {
        if (!string.Equals(ReadString(root, "out_trade_no"), payment.ClientSn, StringComparison.Ordinal))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付查单商户订单号不一致");
        if (!string.Equals(ReadString(root, "mchid"), credentials.MchId, StringComparison.Ordinal))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付商户号不匹配");
        if (ReadAmountFen(root, "total") != WechatPayCrypto.ToFen(payment.Amount))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "支付金额不一致");
    }

    private static void EnsureRefundMatches(JsonElement root, IPayment payment, IPaymentRefund refund)
    {
        if (!string.Equals(ReadString(root, "out_refund_no"), refund.RefundRequestNo, StringComparison.Ordinal))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付退款单号不一致");
        if (!string.Equals(ReadString(root, "out_trade_no"), payment.ClientSn, StringComparison.Ordinal)
            || !string.Equals(refund.ClientSn, payment.ClientSn, StringComparison.Ordinal))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "微信支付退款原支付单号不一致");
        if (ReadAmountFen(root, "refund") != WechatPayCrypto.ToFen(refund.Amount))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "退款金额不一致");
    }

    private static int ReadAmountFen(JsonElement root, string field)
        => root.ValueKind == JsonValueKind.Object
           && root.TryGetProperty("amount", out var amount)
           && amount.ValueKind == JsonValueKind.Object
           && amount.TryGetProperty(field, out var value)
           && value.ValueKind == JsonValueKind.Number
           && value.TryGetInt32(out var fen)
            ? fen
            : -1;

    private static string? ReadString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static async Task<string> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        request.EnableBuffering();
        request.Body.Position = 0;
        using var reader = new StreamReader(request.Body, leaveOpen: true);
        var body = await reader.ReadToEndAsync(cancellationToken);
        request.Body.Position = 0;
        return body;
    }

    private static PaymentCallbackResult Ok()
        => new() { Success = true, ContentType = "application/json", ResponseBody = "{\"code\":\"SUCCESS\",\"message\":\"成功\"}" };

    private static PaymentCallbackResult Fail(string message)
        => new()
        {
            Success = false,
            ContentType = "application/json",
            ResponseBody = JsonSerializer.Serialize(new { code = "FAIL", message }),
        };

    private sealed class NativeOrder
    {
        [JsonPropertyName("appid")] public string AppId { get; set; } = "";
        [JsonPropertyName("mchid")] public string MchId { get; set; } = "";
        [JsonPropertyName("description")] public string Description { get; set; } = "";
        [JsonPropertyName("out_trade_no")] public string OutTradeNo { get; set; } = "";
        [JsonPropertyName("notify_url")] public string NotifyUrl { get; set; } = "";
        [JsonPropertyName("time_expire")] public string? TimeExpire { get; set; }
        [JsonPropertyName("amount")] public AmountBody Amount { get; set; } = new();
    }

    private sealed class AmountBody
    {
        [JsonPropertyName("total")] public int Total { get; set; }
        [JsonPropertyName("currency")] public string Currency { get; set; } = "CNY";
    }

    private sealed class RefundOrder
    {
        [JsonPropertyName("out_trade_no")] public string OutTradeNo { get; set; } = "";
        [JsonPropertyName("out_refund_no")] public string OutRefundNo { get; set; } = "";
        [JsonPropertyName("notify_url")] public string? NotifyUrl { get; set; }
        [JsonPropertyName("amount")] public RefundAmount Amount { get; set; } = new();
    }

    private sealed class RefundAmount
    {
        [JsonPropertyName("refund")] public int Refund { get; set; }
        [JsonPropertyName("total")] public int Total { get; set; }
        [JsonPropertyName("currency")] public string Currency { get; set; } = "CNY";
    }
}
