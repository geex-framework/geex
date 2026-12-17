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
        var status = ShouqianbaOrderStatusMapper.MapPaymentStatus(data.OrderStatus ?? data.Status);
        if (payment.Status != PaymentStatusEnum.Succeeded && status == PaymentStatusEnum.Succeeded
            && (data.ClientSn != payment.ClientSn || data.Status != "SUCCESS" || data.OrderStatus != "PAID"
                || string.IsNullOrWhiteSpace(data.TradeNo) || data.TotalAmount != ShouqianbaAmount.ToFen(payment.Amount)))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "收钱吧未确认同一笔足额扣款, 请核对支付单号/金额/交易号和退款状态.");
        return new PaymentQueryResult
        {
            Status = status,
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
        return MapRefund(response, payment, refund, query: false);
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
        return MapRefund(response, payment, refund, query: true);
    }

    private static PaymentRefundResult MapRefund(ShouqianbaBizResponse<ShouqianbaRefundData> response, IPayment payment, IPaymentRefund refund, bool query)
    {
        var data = response.BizResponse;
        if ((data?.ClientSn != null && data.ClientSn != refund.ClientSn)
            || (data?.RefundRequestNo != null && data.RefundRequestNo != refund.RefundRequestNo))
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "收钱吧返回的退款单号不匹配.");
        var status = response.ResultCode switch
        {
            // 渠道报告该退款已处理时, 需按原请求号查单确认, 不能释放占额.
            "FAIL" when !query && response.ErrorCode != "UPAY_REFUND_ORDER_NOOP" => PaymentRefundStatusEnum.Failed,
            "SUCCESS" when query && data?.Status == "SUCCESS" && data.OrderStatus is "REFUNDED" or "PARTIAL_REFUNDED"
                => PaymentRefundStatusEnum.Succeeded,
            "SUCCESS" when query => ShouqianbaOrderStatusMapper.MapRefundStatus(data?.Status),
            _ => ShouqianbaOrderStatusMapper.MapRefundStatus(response.ResultCode),
        };
        // settlement_amount 是单次退款金额. net_amount 是整笔付款余额, 多笔退款时不能用于匹配本次申请.
        if (status == PaymentRefundStatusEnum.Succeeded
            && (data?.ClientSn != refund.ClientSn || string.IsNullOrWhiteSpace(data.TradeNo)
                || (payment.TransactionId != null && payment.TransactionId != data.TradeNo && payment.TransactionId != data.Sn)
                || (data.SettlementAmount ?? data.RefundAmount) != ShouqianbaAmount.ToFen(refund.Amount)))
            return new PaymentRefundResult { Status = PaymentRefundStatusEnum.Processing };
        return new PaymentRefundResult
        {
            Status = status,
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
