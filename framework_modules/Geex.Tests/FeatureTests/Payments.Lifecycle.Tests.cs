using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Core.Handlers;
using Geex.Extensions.Payments.Infrastructure;
using Geex.Extensions.Payments.Requests;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public partial class PaymentsLifecycleTests(TestApplicationFactory factory) : TestsBase(factory)
{
    private static CreatePaymentRequest Charge() => new()
    {
        RequestNo = ObjectId.GenerateNewId().ToString(),
        Amount = 10m,
        Subject = "Lifecycle",
        BusinessOrderId = ObjectId.GenerateNewId().ToString()
    };

    [Fact]
    public async Task RepeatedPayingSyncPreservesPrepay()
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = (await work.Request(Charge())).Payment;
        await work.SaveChanges();
        var sync = new SyncPaymentRequest(payment.ClientSn);
        await work.Request(sync);
        await work.Request(sync);
        await work.SaveChanges();

        using var check = ScopedService.CreateScope();
        var saved = await check.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRequest(payment.ClientSn));
        saved!.Status.ShouldBe(PaymentStatusEnum.Paying);
        saved.PrepayId.ShouldBe(payment.PrepayId);
    }

    [Fact]
    public async Task StaleProviderQueryCannotUndoSuccess()
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = (Payment)(await work.Request(Charge())).Payment;
        payment.MarkSucceeded("tx");
        payment.ApplyProviderStatus(PaymentStatusEnum.Paying);
        payment.ApplyProviderStatus(PaymentStatusEnum.Failed);
        payment.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        payment.TransactionId.ShouldBe("tx");
    }

    [Fact]
    public async Task ReceiptAfterClosingAwaitsConfirmation()
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = (Payment)(await work.Request(Charge())).Payment;
        payment.MarkClosed();
        await work.SaveChanges();
        var receipt = new CompletePaymentRequest(payment.ClientSn, "late");
        await work.Request(receipt);
        await work.Request(receipt);
        await work.SaveChanges();
        using var check = ScopedService.CreateScope();
        var saved = await check.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRequest(payment.ClientSn));
        saved!.Status.Name.ShouldBe("ReviewRequired");
        saved.PaidAt.ShouldBeNull();
    }

    [Fact]
    public async Task RepeatedProcessingSyncKeepsReservation()
    {
        var (payment, refund) = await Reserve();
        using var scope = ScopedService.CreateScope();
        var handler = WithChannel(scope, new Channel { RefundState = PaymentRefundStatusEnum.Processing });
        var result = await handler.Handle(new SyncPaymentRefundRequest(refund), default);
        await handler.Uow.SaveChanges();
        result.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        using var check = ScopedService.CreateScope();
        var saved = await check.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRequest(payment));
        saved!.RefundedAmount.ShouldBe(0m);
    }

    [Fact]
    public async Task FailedRefundRestoresAvailableBalance()
    {
        var (payment, refund) = await Reserve();
        using var scope = ScopedService.CreateScope();
        var handler = WithChannel(scope, new Channel { RefundState = PaymentRefundStatusEnum.Failed });
        var sync = new SyncPaymentRefundRequest(refund);
        await handler.Handle(sync, default);
        await handler.Handle(sync, default);
        await handler.Uow.SaveChanges();
        using var check = ScopedService.CreateScope();
        var saved = await check.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRequest(payment));
        saved!.RefundedAmount.ShouldBe(0m);
        ((Payment)saved).RemainingRefundableAmount.ShouldBe(10m);
    }

    private async Task<(string Payment, string Refund)> Reserve()
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = (Payment)(await work.Request(Charge())).Payment;
        payment.MarkSucceeded("tx");
        await work.SaveChanges();
        var handler = WithChannel(scope, new Channel());
        var result = await handler.Handle(new CreatePaymentRefundRequest
        {
            ClientSn = payment.ClientSn, Revision = payment.Revision, RefundRequestNo = Guid.NewGuid().ToString("N")[..20], Amount = 7m
        }, default);
        await work.SaveChanges();
        result.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        return (payment.ClientSn, result.RefundRequestNo);
    }

    private static PaymentHandler WithChannel(IServiceScope scope, IPaymentProvider channel)
        => ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider, (IEnumerable<IPaymentProvider>)[channel]);

    private sealed class Channel : IPaymentProvider
    {
        public int Charges;
        public int Queries;
        public int Cancels;
        public Func<Task>? BeforeCancel { get; init; }
        public PaymentProviderResult? Cancellation { get; init; }
        public int Refunds;
        public bool Timeout { get; init; }
        public Func<string, Task>? BeforePrepay { get; init; }
        public Func<Task>? BeforeReserve { get; init; }

        public async Task<IPaymentProvider> PrepareRefundAsync(CreatePaymentRefundRequest request, CancellationToken cancellationToken = default)
        {
            if (BeforeReserve != null) await BeforeReserve();
            return this;
        }
        public PaymentRefundStatusEnum InitialRefundState { get; init; } = PaymentRefundStatusEnum.Processing;
        public PaymentQueryResult? Receipt { get; init; }
        public PaymentProviderEnum Provider => PaymentProviderEnum.Virtual;
        public PaymentRefundStatusEnum RefundState { get; init; } = PaymentRefundStatusEnum.Processing;
        public Func<Task<PaymentRefundResult>>? QueryRefund { get; init; }

        public Task<PaymentRefundResult> RefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken token)
        {
            Interlocked.Increment(ref Refunds);
            if (Timeout) throw new TimeoutException();
            return Task.FromResult(new PaymentRefundResult { Status = InitialRefundState, RefundTradeNo = "receipt" });
        }

        public Task<PaymentRefundResult> QueryRefundAsync(IPayment payment, IPaymentRefund refund, CancellationToken token)
            => QueryRefund?.Invoke() ?? Task.FromResult(new PaymentRefundResult { Status = RefundState });

        public async Task<PaymentPrepayResult> CreatePaymentAsync(IPayment payment, PaymentChannelEnum channel, PaymentCreateContext context, CancellationToken token)
        {
            Interlocked.Increment(ref Charges);
            if (Timeout) throw new TimeoutException();
            if (BeforePrepay != null) await BeforePrepay(payment.ClientSn);
            return new PaymentPrepayResult
            {
                TradeNo = "prepay-trade", PrepayId = "prepay-id", CodeUrl = $"mock://{payment.ClientSn}"
            };
        }
        public Task<PaymentQueryResult> QueryPaymentAsync(IPayment payment, CancellationToken token)
        {
            Interlocked.Increment(ref Queries);
            return Task.FromResult(Receipt ?? throw new NotSupportedException());
        }
        public Task<PaymentProviderResult> RevokePaymentAsync(IPayment payment, CancellationToken token)
            => CancelPaymentAsync(payment, token);
        public async Task<PaymentProviderResult> CancelPaymentAsync(IPayment payment, CancellationToken token)
        {
            Interlocked.Increment(ref Cancels);
            if (BeforeCancel != null) await BeforeCancel();
            return Cancellation ?? throw new NotSupportedException();
        }
        public Task<PaymentCallbackResult> HandlePaymentNotifyAsync(HttpRequest request, CancellationToken token) => throw new NotSupportedException();
        public Task<PaymentCallbackResult> HandleRefundNotifyAsync(HttpRequest request, CancellationToken token) => throw new NotSupportedException();
    }
}
