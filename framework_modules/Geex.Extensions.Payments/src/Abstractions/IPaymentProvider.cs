using Microsoft.AspNetCore.Http;

namespace Geex.Extensions.Payments;

public interface IPaymentProvider
{
    PaymentProviderEnum Provider { get; }
    Task<PaymentPrepayResult> CreatePaymentAsync(IPayment payment, PaymentChannelEnum channel, PaymentCreateContext context, CancellationToken cancellationToken = default);
    Task<PaymentQueryResult> QueryPaymentAsync(IPayment payment, CancellationToken cancellationToken = default);
    Task<PaymentProviderResult> RevokePaymentAsync(IPayment payment, CancellationToken cancellationToken = default);
    Task<PaymentProviderResult> CancelPaymentAsync(IPayment payment, CancellationToken cancellationToken = default);
    Task<PaymentRefundResult> RefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default);
    /// <summary>在预留前准备请求. 只有支持按原号幂等重投的渠道才可返回请求标识.</summary>
    PaymentRefundSubmission PrepareRefund(IPayment payment, IPaymentRefund refund)
        => new(ct => RefundAsync(payment, refund, ct));
    Task<PaymentRefundQueryResult> QueryRefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default);
    Task<PaymentCallbackResult> HandlePaymentNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default);
    Task<PaymentCallbackResult> HandleRefundNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default);
}
