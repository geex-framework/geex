using System.Text;
using System.Text.Json;
using Geex.Extensions.Payments.Core.Handlers;
using Geex.Extensions.Payments.Requests;
using Microsoft.AspNetCore.Http;

namespace Geex.Extensions.Payments.Core.Providers.Shouqianba;

public class ShouqianbaPaymentProvider(ShouqianbaApiClient apiClient, ShouqianbaCredentialsProvider credentialsProvider,
    IUnitOfWork uow) : IPaymentProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public PaymentProviderEnum Provider => PaymentProviderEnum.Shouqianba;

    private ShouqianbaCredentials? PreparedCredentials { get; init; }

    // 只有本次提交使用已校验的配置. 后续查单仍按当前租户配置获取凭证.
    private ShouqianbaPaymentProvider ForSubmission(ShouqianbaCredentials credentials)
        => new(apiClient, credentialsProvider, uow) { PreparedCredentials = credentials };

    public async Task<IPaymentProvider> PreparePaymentAsync(CreatePaymentRequest request, CancellationToken cancellationToken = default)
    {
        var credentials = await credentialsProvider.GetCredentialsAsync(cancellationToken);
        credentials.ValidateOperator();
        if (request.Channel == PaymentChannelEnum.Pay)
        {
            if (string.IsNullOrWhiteSpace(request.AuthCode) || Encoding.UTF8.GetByteCount(request.AuthCode) > 32)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "付款码支付须提供不超过 32 字节的 authCode.");
        }
        else if (request.Channel == PaymentChannelEnum.Precreate)
        {
            if (string.IsNullOrEmpty(credentials.PrecreatePayway) || !credentials.PrecreatePayway.All(char.IsAsciiDigit))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请为当前租户配置数字形式的收钱吧预下单支付方式 PaymentsPrecreatePayway.");
        }
        else
        {
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "收钱吧不支持此支付渠道.");
        }
        using var publicKey = ShouqianbaSignature.OpenPublicKey(apiClient.PublicKey);
        if (publicKey is null)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请在宿主配置有效的收钱吧支付通知公钥 PaymentsModuleOptions.ShouqianbaPublicKey.");
        return ForSubmission(credentials);
    }

    public async Task<IPaymentProvider> PrepareRefundAsync(CreatePaymentRefundRequest request, CancellationToken cancellationToken = default)
    {
        var credentials = await credentialsProvider.GetCredentialsAsync(cancellationToken);
        credentials.ValidateOperator();
        return ForSubmission(credentials);
    }

    public async Task<PaymentPrepayResult> CreatePaymentAsync(IPayment payment, PaymentChannelEnum channel,
        PaymentCreateContext context, CancellationToken cancellationToken = default)
    {
        var credentials = PreparedCredentials ?? await credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new Dictionary<string, object?>
        {
            ["terminal_sn"] = credentials.TerminalSn,
            ["client_sn"] = payment.ClientSn,
            ["total_amount"] = ShouqianbaAmount.ToFen(payment.Amount),
            ["subject"] = payment.Subject,
            ["operator"] = credentials.Operator,
            ["notify_url"] = context.NotifyUrl,
        };

        var pay = channel == PaymentChannelEnum.Pay;
        if (pay) body["dynamic_id"] = context.AuthCode;
        else body["payway"] = credentials.PrecreatePayway;

        var path = pay ? "upay/v2/pay" : "upay/v2/precreate";
        var response = await apiClient.PostAsync<ShouqianbaPaymentData>(path, body, credentials, cancellationToken);
        var data = response.BizResponse;
        if (response.ResultCode == (pay ? "PAY_FAIL" : "PRECREATE_FAIL")
            && (data?.ClientSn is null || data.ClientSn == payment.ClientSn)
            && (data?.TerminalSn is null || data.TerminalSn == credentials.TerminalSn))
        {
            return new PaymentPrepayResult
            {
                OutTradeNo = payment.ClientSn,
                ConfirmedStatus = PaymentStatusEnum.Failed,
            };
        }
        var accepted = pay ? response.ResultCode is "PAY_SUCCESS" or "PAY_IN_PROGRESS" : response.ResultCode == "PRECREATE_SUCCESS";
        if (!accepted || data is null)
            throw new BusinessException(GeexExceptionType.ValidationFailed,
                response.ErrorMessage is { } detail ? new BusinessException(detail) : null,
                message: "收钱吧未确认支付请求, 请按原支付单号查询.");
        var succeeded = response.ResultCode == "PAY_SUCCESS";
        var matches = succeeded ? ConfirmsCharge(payment, data) : MatchesOrder(payment, data);
        if (!matches || data.TerminalSn is not null && data.TerminalSn != credentials.TerminalSn)
            throw new BusinessException(GeexExceptionType.ExternalError, message: "收钱吧返回的支付单号/金额/交易状态不匹配, 请查单核对.");

        return new PaymentPrepayResult
        {
            OutTradeNo = payment.ClientSn,
            PrepayId = data.Sn,
            CodeUrl = data.QrCode,
            TradeNo = data.TradeNo ?? data.Sn,
            ConfirmedStatus = succeeded ? PaymentStatusEnum.Succeeded : null,
        };
    }

    private static bool MatchesOrder(IPayment payment, ShouqianbaPaymentData data)
        => data.ClientSn == payment.ClientSn && !string.IsNullOrWhiteSpace(data.Sn)
            && (payment.PrepayId is null || payment.PrepayId == data.Sn)
            && data.TotalAmount == ShouqianbaAmount.ToFen(payment.Amount);

    private static bool ConfirmsCharge(IPayment payment, ShouqianbaPaymentData data)
        => data.Status == "SUCCESS" && data.OrderStatus == "PAID" && !string.IsNullOrWhiteSpace(data.TradeNo)
            && (payment.TransactionId is null || payment.TransactionId == data.TradeNo)
            && (data.SettlementAmount is null || data.SettlementAmount == data.TotalAmount)
            && (data.NetAmount is null || data.NetAmount == data.TotalAmount)
            && MatchesOrder(payment, data);

    public async Task<PaymentQueryResult> QueryPaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
    {
        var credentials = await credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new { terminal_sn = credentials.TerminalSn, client_sn = payment.ClientSn };
        var response = await apiClient.PostAsync<ShouqianbaPaymentData>("upay/v2/query", body, credentials, cancellationToken);
        var data = response.BizResponse;
        if (response.ResultCode != "SUCCESS" || data is null)
            throw new BusinessException(GeexExceptionType.ValidationFailed,
                response.ErrorMessage is { } detail ? new BusinessException(detail) : null,
                message: "收钱吧查单失败.");
        if (data.ClientSn != payment.ClientSn || data.TerminalSn is not null && data.TerminalSn != credentials.TerminalSn)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "收钱吧返回的终端号或支付单号不匹配.");
        var status = ShouqianbaOrderStatusMapper.MapPaymentStatus(data.OrderStatus);
        if (payment.Status != PaymentStatusEnum.Succeeded && status == PaymentStatusEnum.Succeeded && !ConfirmsCharge(payment, data))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "收钱吧未确认同一笔足额扣款, 请核对支付单号/金额/交易号和退款状态.");
        return new PaymentQueryResult
        {
            CanCancel = data.OrderStatus == "CREATED" && data.Status == "CREATED",
            Status = status,
            TransactionId = data.TradeNo ?? data.Sn,
            TradeNo = data.TradeNo ?? data.Sn,
        };
    }

    public Task<PaymentProviderResult> RevokePaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
        => CancelPaymentAsync(payment, cancellationToken);

    public async Task<PaymentProviderResult> CancelPaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
    {
        var credentials = await credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new { terminal_sn = credentials.TerminalSn, client_sn = payment.ClientSn };
        var response = await apiClient.PostAsync<ShouqianbaPaymentData>("upay/v2/cancel", body, credentials, cancellationToken);
        var data = response.BizResponse;
        return new PaymentProviderResult
        {
            Success = response.ResultCode is "CANCEL_SUCCESS" or "CANCEL_ABORT_SUCCESS"
                && (data?.ClientSn is null || data.ClientSn == payment.ClientSn)
                && (data?.TerminalSn is null || data.TerminalSn == credentials.TerminalSn),
            TradeNo = data?.TradeNo ?? data?.Sn,
            Message = response.ErrorMessage,
        };
    }

    public async Task<PaymentRefundResult> RefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default)
    {
        var credentials = PreparedCredentials ?? await credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new
        {
            terminal_sn = credentials.TerminalSn,
            client_sn = payment.ClientSn,
            refund_request_no = refund.RefundRequestNo,
            refund_amount = ShouqianbaAmount.ToFen(refund.Amount),
            @operator = credentials.Operator,
        };
        var response = await apiClient.PostAsync<ShouqianbaRefundData>("upay/v2/refund", body, credentials, cancellationToken);
        return MapRefund(response, credentials, payment, refund, query: false);
    }

    public async Task<PaymentRefundResult> QueryRefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default)
    {
        var credentials = await credentialsProvider.GetCredentialsAsync(cancellationToken);
        var body = new { terminal_sn = credentials.TerminalSn, client_sn = payment.ClientSn, refund_request_no = refund.RefundRequestNo };
        var response = await apiClient.PostAsync<ShouqianbaRefundData>("upay/v2/query", body, credentials, cancellationToken);
        return MapRefund(response, credentials, payment, refund, query: true);
    }

    private static PaymentRefundResult MapRefund(ShouqianbaBizResponse<ShouqianbaRefundData> response,
        ShouqianbaCredentials credentials, IPayment payment, IPaymentRefund refund, bool query)
    {
        var data = response.BizResponse;
        if ((data?.ClientSn is not null && data.ClientSn != refund.ClientSn)
            || (data?.TerminalSn is not null && data.TerminalSn != credentials.TerminalSn)
            || (data?.RefundRequestNo is not null && data.RefundRequestNo != refund.RefundRequestNo))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "收钱吧返回的终端或退款单号不匹配.");
        var status = response.ResultCode switch
        {
            // 渠道报告该退款已处理时, 需按原请求号查单确认, 不能释放占额.
            "FAIL" when !query && response.ErrorCode != "UPAY_REFUND_ORDER_NOOP" => PaymentRefundStatusEnum.Failed,
            "SUCCESS" when query && data?.Status == "SUCCESS" => PaymentRefundStatusEnum.Succeeded,
            "SUCCESS" when query && data?.ClientSn == refund.ClientSn => ShouqianbaOrderStatusMapper.MapRefundStatus(data.Status),
            _ when !query => ShouqianbaOrderStatusMapper.MapRefundStatus(response.ResultCode),
            _ => PaymentRefundStatusEnum.Processing,
        };
        // settlement_amount 是单次退款金额. 首次明确拒绝可缺少回执, 但不能用矛盾回执释放占额.
        if (data is not null
            && ((data.TotalAmount is not null && data.TotalAmount != ShouqianbaAmount.ToFen(payment.Amount))
                || (data.SettlementAmount is not null && data.SettlementAmount != ShouqianbaAmount.ToFen(refund.Amount))
                || (data.TradeNo is not null && payment.TransactionId is not null
                    && payment.TransactionId != data.TradeNo && payment.TransactionId != data.Sn)))
            return new PaymentRefundResult { Status = PaymentRefundStatusEnum.Processing };
        if (status == PaymentRefundStatusEnum.Succeeded || query && status == PaymentRefundStatusEnum.Failed)
        {
            if (data?.ClientSn != refund.ClientSn || string.IsNullOrWhiteSpace(data.TradeNo)
                || data.TotalAmount is null || data.SettlementAmount is null)
                return new PaymentRefundResult { Status = PaymentRefundStatusEnum.Processing };
            if (status == PaymentRefundStatusEnum.Succeeded &&
                (data.Status != "SUCCESS" || data.OrderStatus is not ("REFUNDED" or "PARTIAL_REFUNDED")))
                return new PaymentRefundResult { Status = PaymentRefundStatusEnum.Processing };
        }
        return new PaymentRefundResult { Status = status, RefundTradeNo = data?.Sn, TradeNo = data?.TradeNo };
    }

    public async Task<PaymentCallbackResult> HandlePaymentNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        using var body = new MemoryStream();
        await request.Body.CopyToAsync(body, cancellationToken);
        var bytes = body.GetBuffer().AsMemory(0, (int)body.Length);
        if (request.Headers.Authorization.Count != 1
            || !ShouqianbaSignature.VerifyNotification(bytes.Span, request.Headers.Authorization, apiClient.PublicKey))
            return FailCallback("invalid signature");

        ShouqianbaPaymentData? payload;
        try { payload = JsonSerializer.Deserialize<ShouqianbaPaymentData>(bytes.Span, JsonOptions); }
        catch (JsonException) { return FailCallback("invalid payload"); }
        if (string.IsNullOrWhiteSpace(payload?.ClientSn)) return FailCallback("invalid payload");

        // 官方通知的必填字段不含 terminal_sn. 若渠道附带终端号, 还需与当前租户的配置一致.
        if (payload.TerminalSn is not null
            && payload.TerminalSn != (await credentialsProvider.GetCredentialsAsync(cancellationToken)).TerminalSn)
            return FailCallback("invalid terminal");

        var receipt = new CompletePaymentRequest(payload.ClientSn, payload.TradeNo);
        var accepted = await new PaymentAttempts(uow).ReceivePayment(receipt, Provider, cancellationToken, payment => ConfirmsCharge(payment, payload));
        if (!accepted) return FailCallback("invalid payment");
        return new PaymentCallbackResult { Success = true, ClientSn = payload.ClientSn, TransactionId = payload.TradeNo };
    }

    public Task<PaymentCallbackResult> HandleRefundNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(FailCallback("refund notifications are not supported"));

    private static PaymentCallbackResult FailCallback(string message)
        => new() { Success = false, ResponseBody = message, ContentType = "text/plain" };
}
