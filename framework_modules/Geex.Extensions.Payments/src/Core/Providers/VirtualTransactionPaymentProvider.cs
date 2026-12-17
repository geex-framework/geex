using Geex.Extensions.Payments.Core.Tasks;
using Geex.Extensions.Payments.Infrastructure;
using Geex.Extensions.Payments.Requests;
using Geex.Extensions.Payments.Core.Handlers;
using Microsoft.AspNetCore.Http;

namespace Geex.Extensions.Payments.Core.Providers;

public class VirtualTransactionPaymentProvider : IPaymentProvider
{
    private readonly IUnitOfWork _uow;
    private readonly PaymentsModuleOptions _options;

    public VirtualTransactionPaymentProvider(IUnitOfWork uow, PaymentsModuleOptions options)
    {
        _uow = uow;
        _options = options;
    }

    public PaymentProviderEnum Provider => PaymentProviderEnum.Virtual;

    public Task<PaymentPrepayResult> CreatePaymentAsync(IPayment payment, PaymentChannelEnum channel, PaymentCreateContext context, CancellationToken cancellationToken = default)
    {
        var prepayId = $"virtual-prepay-{payment.ClientSn}";
        var result = new PaymentPrepayResult
        {
            OutTradeNo = payment.ClientSn,
            PrepayId = prepayId,
            TradeNo = prepayId,
            CodeUrl = channel == PaymentChannelEnum.Precreate ? $"virtual://pay/{payment.ClientSn}" : null,
        };

        if (_options.VirtualTransactionSimulateCallbacks)
            SchedulePaymentCallback(payment.ClientSn, prepayId, payment.TenantCode);
        return Task.FromResult(result);
    }

    public Task<PaymentQueryResult> QueryPaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
        => Task.FromResult(new PaymentQueryResult
        {
            Status = payment.Status == PaymentStatusEnum.ReviewRequired && payment.TransactionId is not null
                ? PaymentStatusEnum.Succeeded
                : payment.Status,
            TransactionId = payment.TransactionId ?? payment.TradeNo,
            TradeNo = payment.TradeNo,
        });

    public Task<PaymentProviderResult> RevokePaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
        => Task.FromResult(new PaymentProviderResult { Success = true, TradeNo = payment.TradeNo });

    public Task<PaymentProviderResult> CancelPaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
        => Task.FromResult(new PaymentProviderResult { Success = true, TradeNo = payment.TradeNo });

    public Task<PaymentRefundResult> RefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default)
    {
        var result = new PaymentRefundResult
        {
            Status = PaymentRefundStatusEnum.Succeeded,
            RefundTradeNo = $"virtual-refund-{refund.RefundRequestNo}",
            TradeNo = payment.TradeNo,
        };
        if (_options.VirtualTransactionSimulateCallbacks)
            ScheduleRefundCallback(refund, result.RefundTradeNo);
        return Task.FromResult(result);
    }

    public Task<PaymentRefundResult> QueryRefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default)
        => Task.FromResult(new PaymentRefundResult
        {
            Status = refund.Status,
            RefundTradeNo = refund.RefundTradeNo,
            TradeNo = refund.TradeNo,
        });

    public async Task<PaymentCallbackResult> HandlePaymentNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync(cancellationToken);
        var payload = System.Text.Json.JsonSerializer.Deserialize<VirtualCallbackPayload>(body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (payload?.ClientSn is null)
            return new PaymentCallbackResult { Success = false, ResponseBody = "invalid payload" };

        await new PaymentAttempts(_uow).Receive(new CompletePaymentRequest(payload.ClientSn, payload.TransactionId ?? $"virtual-tx-{payload.ClientSn}"), cancellationToken);
        return new PaymentCallbackResult { Success = true, ClientSn = payload.ClientSn };
    }

    public async Task<PaymentCallbackResult> HandleRefundNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync(cancellationToken);
        var payload = System.Text.Json.JsonSerializer.Deserialize<VirtualRefundCallbackPayload>(body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (payload?.RefundRequestNo is null)
            return new PaymentCallbackResult { Success = false, ResponseBody = "invalid payload" };

                var status = payload.Status switch
        {
            null or nameof(PaymentRefundStatusEnum.Succeeded) => PaymentRefundStatusEnum.Succeeded,
            nameof(PaymentRefundStatusEnum.Failed) => PaymentRefundStatusEnum.Failed,
            nameof(PaymentRefundStatusEnum.Processing) => PaymentRefundStatusEnum.Processing,
            _ => null,
        };
        if (status is null)
            return new PaymentCallbackResult { Success = false, ResponseBody = "invalid status" };
        await new PaymentAttempts(_uow).Receive(new CompletePaymentRefundRequest(payload.RefundRequestNo, payload.RefundTradeNo, status, payload.ClientSn), cancellationToken);
        return new PaymentCallbackResult { Success = true };
    }

    private TimeSpan CallbackDelay => TimeSpan.FromSeconds(Math.Max(0, _options.VirtualTransactionCallbackDelaySeconds));

    private void SchedulePaymentCallback(string clientSn, string transactionId, string tenantCode)
    {
        _uow.ScheduleFireAndForgetTask(new VirtualPaymentCallbackTask(new VirtualPaymentCallbackParam(clientSn, transactionId, tenantCode)), afterSaveChange: true, delay: CallbackDelay);
    }

    private void ScheduleRefundCallback(IPaymentRefund refund, string? refundTradeNo)
    {
        _uow.ScheduleFireAndForgetTask(new VirtualRefundCallbackTask(new VirtualRefundCallbackParam(refund.RefundRequestNo, refundTradeNo, refund.ClientSn, refund.TenantCode)), afterSaveChange: true, delay: CallbackDelay);
    }

    private sealed class VirtualCallbackPayload
    {
        public string? ClientSn { get; set; }
        public string? TransactionId { get; set; }
    }

    private sealed class VirtualRefundCallbackPayload
    {
        public string? ClientSn { get; set; }
        public string? Status { get; set; }
        public string? RefundRequestNo { get; set; }
        public string? RefundTradeNo { get; set; }
    }
}
