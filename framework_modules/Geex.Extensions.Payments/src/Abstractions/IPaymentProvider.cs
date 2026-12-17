using Geex.Extensions.Payments.Requests;
using Microsoft.AspNetCore.Http;

namespace Geex.Extensions.Payments;

public interface IPaymentProvider
{
    PaymentProviderEnum Provider { get; }

    /// <summary>登记新支付前校验本地输入和配置, 返回仅用于本次提交的渠道实例. 并发重试时可能重复执行, 不得发起渠道交易.</summary>
    Task<IPaymentProvider> PreparePaymentAsync(CreatePaymentRequest request, CancellationToken cancellationToken = default) => Task.FromResult(this);

    /// <summary>新退款占额前校验本地输入和配置, 返回仅用于本次提交的渠道实例. 不得发起渠道交易.</summary>
    Task<IPaymentProvider> PrepareRefundAsync(CreatePaymentRefundRequest request, CancellationToken cancellationToken = default) => Task.FromResult(this);

    Task<PaymentPrepayResult> CreatePaymentAsync(IPayment payment, PaymentChannelEnum channel, PaymentCreateContext context, CancellationToken cancellationToken = default);
    Task<PaymentQueryResult> QueryPaymentAsync(IPayment payment, CancellationToken cancellationToken = default);
    Task<PaymentProviderResult> RevokePaymentAsync(IPayment payment, CancellationToken cancellationToken = default);
    Task<PaymentProviderResult> CancelPaymentAsync(IPayment payment, CancellationToken cancellationToken = default);
    Task<PaymentRefundResult> RefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default);
    Task<PaymentRefundResult> QueryRefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default);
    Task<PaymentCallbackResult> HandlePaymentNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default);
    Task<PaymentCallbackResult> HandleRefundNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default);
}
