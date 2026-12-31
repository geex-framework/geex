using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Mocking.Core.Entities;
using Geex.Extensions.Payments;
using Geex.MultiTenant;
using Geex.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.Mocking.Core.Decorators;

public class MockPaymentProvider : IPaymentProvider
{
    private readonly IPaymentProvider _inner;
    private readonly IUnitOfWork _uow;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly LazyService<ICurrentTenant>? _currentTenant;

    public MockPaymentProvider(IPaymentProvider inner, IUnitOfWork uow, IHttpContextAccessor httpContextAccessor, LazyService<ICurrentTenant>? currentTenant = null)
    {
        _inner = inner;
        _uow = uow;
        _httpContextAccessor = httpContextAccessor;
        _currentTenant = currentTenant;
    }

    public PaymentProviderEnum Provider => _inner.Provider;

    public async Task<PaymentPrepayResult> CreatePaymentAsync(IPayment payment, PaymentChannelEnum channel, PaymentCreateContext context, CancellationToken cancellationToken = default)
    {
        var input = JsonSerializer.SerializeToNode(new
        {
            payment.ClientSn,
            payment.RequestNo,
            channel = channel.Value,
            payment.Amount,
            payment.Subject,
        });
        if (await Match<PaymentPrepayResult>(nameof(CreatePaymentAsync), input, cancellationToken) is { } result)
            return result;

        var origin = ResolveTrustedOrigin();
        var token = MockRule.CreateOpaqueToken();
        var transaction = new MockPaymentTransaction(
            token,
            payment.ClientSn,
            origin,
            payment.Amount,
            payment.Currency,
            payment.Subject,
            payment.Provider,
            channel,
            DateTimeOffset.Now.AddMinutes(30),
            _currentTenant?.Value?.Code ?? payment.TenantCode);
        await _uow.SaveMockReceipt(transaction, payment.TenantCode, cancellationToken);

        return new PaymentPrepayResult
        {
            OutTradeNo = payment.ClientSn,
            PrepayId = transaction.PrepayId,
            TradeNo = transaction.TradeNo,
            CodeUrl = channel == PaymentChannelEnum.Precreate ? $"{origin}/mocking/payments/{token}" : null,
        };
    }

    public async Task<PaymentQueryResult> QueryPaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
    {
        var input = JsonSerializer.SerializeToNode(new { payment.ClientSn, payment.RequestNo, payment.Amount });
        if (await Match<PaymentQueryResult>(nameof(QueryPaymentAsync), input, cancellationToken) is { } result)
            return result;

        var transaction = _uow.Query<MockPaymentTransaction>().FirstOrDefault(x => x.ClientSn == payment.ClientSn);
        if (transaction is not null)
        {
            var status = transaction.CheckStatus();
            return new PaymentQueryResult
            {
                CanCancel = status == PaymentStatusEnum.Paying,
                Status = status,
                TransactionId = transaction.TransactionId,
                TradeNo = transaction.TradeNo,
            };
        }

        return await _inner.QueryPaymentAsync(payment, cancellationToken);
    }

    public Task<PaymentProviderResult> RevokePaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
        => Cancel(payment, revoke: true, cancellationToken);

    public Task<PaymentProviderResult> CancelPaymentAsync(IPayment payment, CancellationToken cancellationToken = default)
        => Cancel(payment, revoke: false, cancellationToken);

    private async Task<PaymentProviderResult> Cancel(IPayment payment, bool revoke, CancellationToken token)
    {
        using var scope = _uow.ServiceProvider.CreateScope();
        using var tenant = scope.ServiceProvider.GetService<ICurrentTenant>()?.Change(payment.TenantCode);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var transaction = work.Query<MockPaymentTransaction>().FirstOrDefault(x => x.ClientSn == payment.ClientSn);
        if (transaction == null)
            return revoke ? await _inner.RevokePaymentAsync(payment, token) : await _inner.CancelPaymentAsync(payment, token);

        if (revoke) transaction.MarkRevoked();
        else transaction.ConfirmClosed();
        await work.SaveChanges(token);
        return new PaymentProviderResult { Success = true, TradeNo = transaction.TradeNo };
    }

    public async Task<PaymentRefundResult> RefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default)
    {
        var input = JsonSerializer.SerializeToNode(new { payment.ClientSn, refund.RefundRequestNo, refund.Amount });
        if (await Match<PaymentRefundResult>(nameof(RefundAsync), input, cancellationToken) is { } result)
            return result;

        var mockRefund = new MockPaymentRefund(payment.ClientSn, refund.RefundRequestNo, refund.Amount, payment.TradeNo);
        mockRefund.MarkSucceeded();
        await _uow.SaveMockReceipt(mockRefund, payment.TenantCode, cancellationToken);
        return new PaymentRefundResult
        {
            Status = PaymentRefundStatusEnum.Succeeded,
            RefundTradeNo = mockRefund.RefundTradeNo,
            TradeNo = payment.TradeNo,
        };
    }

    public async Task<PaymentRefundResult> QueryRefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken cancellationToken = default)
    {
        var input = JsonSerializer.SerializeToNode(new { payment.ClientSn, refund.RefundRequestNo, refund.Amount });
        if (await Match<PaymentRefundResult>(nameof(QueryRefundAsync), input, cancellationToken) is { } result)
            return result;

        var mockRefund = _uow.Query<MockPaymentRefund>().FirstOrDefault(x =>
            x.PaymentClientSn == payment.ClientSn && x.RefundRequestNo == refund.RefundRequestNo);
        if (mockRefund is not null)
        {
            return new PaymentRefundResult
            {
                Status = mockRefund.Status,
                RefundTradeNo = mockRefund.RefundTradeNo,
                TradeNo = mockRefund.TradeNo,
            };
        }

        return await _inner.QueryRefundAsync(payment, refund, cancellationToken);
    }

    public Task<PaymentCallbackResult> HandlePaymentNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default)
        => _inner.HandlePaymentNotifyAsync(request, cancellationToken);

    public Task<PaymentCallbackResult> HandleRefundNotifyAsync(HttpRequest request, CancellationToken cancellationToken = default)
        => _inner.HandleRefundNotifyAsync(request, cancellationToken);

    private async Task<T?> Match<T>(string operation, JsonNode? input, CancellationToken cancellationToken) where T : class
    {
        var rule = _uow.FindMatchingRule(MockTargetEnum.PaymentProvider, operation, input);
        if (rule is null) return null;
        await rule.ApplyDelayAsync(cancellationToken);
        if (rule.Outcome == MockOutcomeEnum.Throw)
            throw rule.CreateThrowException();
        return rule.DeserializeResponse<T>(JsonExtension.DefaultSerializeSettings);
    }

    private string ResolveTrustedOrigin()
    {
        var request = _httpContextAccessor.HttpContext?.Request
                      ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "HttpContext is required to build mock payment URL.");
        var origin = request.Headers.Origin.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(origin))
        {
            return origin.TrimEnd('/');
        }

        return $"{request.Scheme}://{request.Host}".TrimEnd('/');
    }
}
