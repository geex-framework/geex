using System.Text.Json;
using Geex.Extensions.Payments.Infrastructure;
using Geex.Extensions.Payments.Requests;
using Geex.Extensions.Payments.Core.Handlers;
using Microsoft.AspNetCore.Http;

namespace Geex.Extensions.Payments.Core.Providers.Shouqianba;

public class ShouqianbaPaymentProvider : IPaymentProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly ShouqianbaApiClient _apiClient;
    private readonly ShouqianbaCredentialsProvider _credentialsProvider;
    private readonly IUnitOfWork _uow;

    public ShouqianbaPaymentProvider(ShouqianbaApiClient apiClient, ShouqianbaCredentialsProvider credentialsProvider, IUnitOfWork uow)
    {
        _apiClient = apiClient;
        _credentialsProvider = credentialsProvider;
        _uow = uow;
    }

    public PaymentProviderEnum Provider => PaymentProviderEnum.Shouqianba;

    public async Task<PaymentPrepayResult> CreatePaymentAsync(IPayment payment, PaymentChannelEnum channel, PaymentCreateContext context, CancellationToken cancellationToken = default)
    {
        var credentials = await _credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new Dictionary<string, object?>
        {
            ["terminal_sn"] = credentials.TerminalSn,
            ["client_sn"] = payment.ClientSn,
            ["total_amount"] = ShouqianbaAmount.ToFen(payment.Amount),
            ["subject"] = payment.Subject,
            ["notify_url"] = context.NotifyUrl,
        };

        var path = channel == PaymentChannelEnum.Pay ? "upay/v2/pay" : "upay/v2/precreate";
        if (channel == PaymentChannelEnum.Pay)
            body["dynamic_id"] = context.AuthCode;

        var response = await _apiClient.PostAsync<ShouqianbaPaymentData>(path, body, credentials, cancellationToken);
        var data = response.BizResponse;
        if (!IsSuccess(response.ResultCode) || data is null)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: response.ErrorMessage ?? "Shouqianba create payment failed.");

        return new PaymentPrepayResult
        {
            OutTradeNo = payment.ClientSn,
            PrepayId = data.Sn,
            CodeUrl = data.QrCode,
            TradeNo = data.TradeNo ?? data.Sn,
        };
    }

    public async Task<PaymentQueryResult> QueryPaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
    {
        var credentials = await _credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new Dictionary<string, object?>
        {
            ["terminal_sn"] = credentials.TerminalSn,
            ["client_sn"] = payment.ClientSn,
        };
        var response = await _apiClient.PostAsync<ShouqianbaPaymentData>("upay/v2/query", body, credentials, cancellationToken);
        var data = response.BizResponse;
        if (!IsSuccess(response.ResultCode) || data is null)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: response.ErrorMessage ?? "Shouqianba query payment failed.");

        if (data.ClientSn is not null && data.ClientSn != payment.ClientSn)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "收钱吧返回的支付单号不匹配.");
        return new PaymentQueryResult
        {
            Status = ShouqianbaOrderStatusMapper.MapPaymentStatus(data.OrderStatus ?? data.Status),
            TransactionId = data.TradeNo ?? data.Sn,
            TradeNo = data.TradeNo ?? data.Sn,
        };
    }

    public async Task<PaymentProviderResult> RevokePaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
    {
        var credentials = await _credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new Dictionary<string, object?>
        {
            ["terminal_sn"] = credentials.TerminalSn,
            ["client_sn"] = payment.ClientSn,
        };
        var response = await _apiClient.PostAsync<ShouqianbaPaymentData>("upay/v2/revoke", body, credentials, cancellationToken);
        return MapProviderResult(response);
    }

    public async Task<PaymentProviderResult> CancelPaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
    {
        var credentials = await _credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new Dictionary<string, object?>
        {
            ["terminal_sn"] = credentials.TerminalSn,
            ["client_sn"] = payment.ClientSn,
        };
        var response = await _apiClient.PostAsync<ShouqianbaPaymentData>("upay/v2/cancel", body, credentials, cancellationToken);
        return MapProviderResult(response);
    }

    public async Task<PaymentRefundResult> RefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default)
    {
        var credentials = await _credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new Dictionary<string, object?>
        {
            ["terminal_sn"] = credentials.TerminalSn,
            ["client_sn"] = payment.ClientSn,
            ["refund_request_no"] = refund.RefundRequestNo,
            ["refund_amount"] = ShouqianbaAmount.ToFen(refund.Amount),
            ["operator"] = "system",
        };
        var response = await _apiClient.PostAsync<ShouqianbaRefundData>("upay/v2/refund", body, credentials, cancellationToken);
        return MapRefund(response, refund, query: false);
    }

    public async Task<PaymentRefundResult> QueryRefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default)
    {
        var credentials = await _credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new Dictionary<string, object?>
        {
            ["terminal_sn"] = credentials.TerminalSn,
            ["client_sn"] = payment.ClientSn,
            ["refund_request_no"] = refund.RefundRequestNo,
        };
        var response = await _apiClient.PostAsync<ShouqianbaRefundData>("upay/v2/query", body, credentials, cancellationToken);
        return MapRefund(response, refund, query: true);
    }

    private static PaymentRefundResult MapRefund(ShouqianbaBizResponse<ShouqianbaRefundData> response, IPaymentRefund refund, bool query)
    {
        var data = response.BizResponse;
        if ((data?.ClientSn != null && data.ClientSn != refund.ClientSn)
            || (data?.RefundRequestNo != null && data.RefundRequestNo != refund.RefundRequestNo))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "收钱吧返回的退款单号不匹配.");
        return new PaymentRefundResult
        {
            Status = response.ResultCode switch
            {
                "FAIL" when !query => PaymentRefundStatusEnum.Failed,
                "SUCCESS" when query && data?.Status == "SUCCESS" && data.OrderStatus is "REFUNDED" or "PARTIAL_REFUNDED"
                    => PaymentRefundStatusEnum.Succeeded,
                "SUCCESS" when query => ShouqianbaOrderStatusMapper.MapRefundStatus(data?.Status),
                _ => ShouqianbaOrderStatusMapper.MapRefundStatus(response.ResultCode),
            },
            RefundTradeNo = data?.Sn,
            TradeNo = data?.TradeNo,
        };
    }

    public async Task<PaymentCallbackResult> HandlePaymentNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        var body = await ReadBodyAsync(request, cancellationToken);
        if (!ShouqianbaSignature.TryParseAuthorization(request.Headers.Authorization, out var terminalSn, out var sign))
            return FailCallback("invalid authorization");

        var credentials = await _credentialsProvider.TryGetCredentialsByTerminalSnAsync(terminalSn, cancellationToken);
        if (credentials is null || !ShouqianbaSignature.TryVerify(body, terminalSn, sign, credentials.TerminalKey, out _))
            return FailCallback("invalid signature");

        var payload = JsonSerializer.Deserialize<ShouqianbaNotifyPayload>(body, JsonOptions);
        if (payload?.ClientSn is null)
            return FailCallback("invalid payload");

        var status = ShouqianbaOrderStatusMapper.MapPaymentStatus(payload.OrderStatus ?? payload.Status);
        if (status == PaymentStatusEnum.Succeeded)
        {
            await new PaymentAttempts(_uow).Receive(new CompletePaymentRequest(payload.ClientSn, payload.TradeNo ?? payload.Sn), cancellationToken);
        }

        return new PaymentCallbackResult { Success = true, ClientSn = payload.ClientSn, TransactionId = payload.TradeNo };
    }

    public async Task<PaymentCallbackResult> HandleRefundNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        var body = await ReadBodyAsync(request, cancellationToken);
        if (!ShouqianbaSignature.TryParseAuthorization(request.Headers.Authorization, out var terminalSn, out var sign))
            return FailCallback("invalid authorization");

        var credentials = await _credentialsProvider.TryGetCredentialsByTerminalSnAsync(terminalSn, cancellationToken);
        if (credentials is null || !ShouqianbaSignature.TryVerify(body, terminalSn, sign, credentials.TerminalKey, out _))
            return FailCallback("invalid signature");

        var payload = JsonSerializer.Deserialize<ShouqianbaNotifyPayload>(body, JsonOptions);
        if (payload?.RefundRequestNo is null)
            return FailCallback("invalid payload");

        var status = ShouqianbaOrderStatusMapper.MapRefundStatus(payload.Status ?? payload.OrderStatus);
        await new PaymentAttempts(_uow).Receive(new CompletePaymentRefundRequest(payload.RefundRequestNo, payload.Sn ?? payload.TradeNo, status, payload.ClientSn), cancellationToken);

        return new PaymentCallbackResult { Success = true, ClientSn = payload.ClientSn };
    }

    private static bool IsSuccess(string? resultCode)
        => resultCode is "PRECREATE_SUCCESS" or "PAY_SUCCESS" or "PAY_IN_PROGRESS" or "CANCEL_SUCCESS" or "REVOKE_SUCCESS"
           || string.Equals(resultCode, "SUCCESS", StringComparison.OrdinalIgnoreCase);

    private static PaymentProviderResult MapProviderResult(ShouqianbaBizResponse<ShouqianbaPaymentData> response)
        => new()
        {
            Success = IsSuccess(response.ResultCode),
            TradeNo = response.BizResponse?.TradeNo ?? response.BizResponse?.Sn,
            Message = response.ErrorMessage,
        };

    private static async Task<string> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        request.EnableBuffering();
        using var reader = new StreamReader(request.Body, leaveOpen: true);
        var body = await reader.ReadToEndAsync(cancellationToken);
        request.Body.Position = 0;
        return body;
    }

    private static PaymentCallbackResult FailCallback(string message)
        => new() { Success = false, ResponseBody = message, ContentType = "text/plain" };
}
