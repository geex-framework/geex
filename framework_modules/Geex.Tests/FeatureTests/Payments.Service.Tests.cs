using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Core.Jobs;
using Geex.Extensions.Payments.Events;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class PaymentsServiceTests : TestsBase
{
    public PaymentsServiceTests(TestApplicationFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task CreatePaymentServiceShouldWork()
    {
        using var scope = ScopedService.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var result = await uow.Request(new CreatePaymentRequest
        {
            Amount = 9.99m,
            Subject = "test payment",
            Channel = PaymentChannelEnum.Precreate,
        });
        await uow.SaveChanges();

        result.Payment.ShouldNotBeNull();
        result.Payment.Status.ShouldBe(PaymentStatusEnum.Paying);
        result.Prepay.CodeUrl.ShouldNotBeNullOrWhiteSpace();
        result.Prepay.OutTradeNo.ShouldBe(result.Payment.ClientSn);
    }

    [Fact]
    public async Task QueryPaymentServiceShouldWork()
    {
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 1m,
                Subject = "query test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
        }

        using var verifyScope = ScopedService.CreateScope();
        var verifyUow = verifyScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = await verifyUow.Request(new GetPaymentRequest(clientSn));
        payment.ShouldNotBeNull();
        payment!.Subject.ShouldBe("query test");
    }

    [Fact]
    public async Task ClosePaymentServiceShouldWork()
    {
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 2m,
                Subject = "close test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
        }

        using var closeScope = ScopedService.CreateScope();
        var closeUow = closeScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var closed = await closeUow.Request(new ClosePaymentRequest(clientSn));
        await closeUow.SaveChanges();
        closed.Status.ShouldBe(PaymentStatusEnum.Closed);
    }

    [Fact]
    public async Task ClosePaymentShouldRaiseClosedEventOnce()
    {
        var businessOrderId = ObjectId.GenerateNewId().ToString();
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 2m,
                Subject = "close event test",
                BusinessOrderId = businessOrderId,
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
        }

        using (var closeScope = ScopedService.CreateScope())
        {
            var closeUow = closeScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await closeUow.Request(new ClosePaymentRequest(clientSn));
            var closedEvent = closeUow.DbContext.DomainEvents.OfType<PaymentClosedEvent>().ShouldHaveSingleItem();
            closedEvent.ClientSn.ShouldBe(clientSn);
            closedEvent.BusinessOrderId.ShouldBe(businessOrderId);
            closedEvent.Status.ShouldBe(PaymentStatusEnum.Closed);
            await closeUow.SaveChanges();
        }

        using var againScope = ScopedService.CreateScope();
        var againUow = againScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var closedAgain = await againUow.Request(new ClosePaymentRequest(clientSn));
        closedAgain.Status.ShouldBe(PaymentStatusEnum.Closed);
        againUow.DbContext.DomainEvents.OfType<PaymentClosedEvent>().ShouldBeEmpty();
    }

    [Fact]
    public async Task RevokePaymentShouldRaiseClosedEvent()
    {
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 2m,
                Subject = "revoke event test",
                BusinessOrderId = ObjectId.GenerateNewId().ToString(),
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
        }

        using var revokeScope = ScopedService.CreateScope();
        var revokeUow = revokeScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var revoked = await revokeUow.Request(new RevokePaymentRequest(clientSn));
        revoked.Status.ShouldBe(PaymentStatusEnum.Revoked);
        revokeUow.DbContext.DomainEvents.OfType<PaymentClosedEvent>().ShouldHaveSingleItem().Status.ShouldBe(PaymentStatusEnum.Revoked);
    }

    [Fact]
    public async Task SyncPayingPaymentShouldStayPaying()
    {
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 3m,
                Subject = "paying sync test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
        }

        using var syncScope = ScopedService.CreateScope();
        var syncUow = syncScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = await syncUow.Request(new SyncPaymentRequest(clientSn));
        await syncUow.SaveChanges();
        payment.Status.ShouldBe(PaymentStatusEnum.Paying);
    }

    [Fact]
    public void ProcessingRefundShouldAcceptRepeatedProcessingStatus()
    {
        var payment = new Payment(new CreatePaymentRequest { Amount = 5m, Subject = "refund processing test" }, $"PAY{ObjectId.GenerateNewId()}", new PaymentsModuleOptions());
        var refund = new PaymentRefund(payment, new CreatePaymentRefundRequest { ClientSn = payment.ClientSn, Amount = 5m }, $"REF{ObjectId.GenerateNewId()}");
        refund.MarkProcessing();

        refund.ApplyProviderStatus(PaymentRefundStatusEnum.Processing);

        refund.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
    }

    [Fact]
    public async Task PaymentCallbackServiceShouldBeIdempotent()
    {
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 3m,
                Subject = "callback test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
        }

        await Task.Delay(200);

        using (var callbackScope = ScopedService.CreateScope())
        {
            var callbackUow = callbackScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await callbackUow.Request(new CompletePaymentRequest(clientSn, "tx-1"));
            await callbackUow.SaveChanges();
            await callbackUow.Request(new CompletePaymentRequest(clientSn, "tx-2"));
            await callbackUow.SaveChanges();
        }

        using var verifyScope = ScopedService.CreateScope();
        var verifyUow = verifyScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = await verifyUow.Request(new GetPaymentRequest(clientSn));
        payment!.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        payment.TransactionId.ShouldBe("tx-1");
    }

    [Fact]
    public async Task CreateRefundServiceShouldWork()
    {
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 10m,
                Subject = "refund test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
            await uow.Request(new CompletePaymentRequest(clientSn, "tx-refund"));
            await uow.SaveChanges();
        }

        using var refundScope = ScopedService.CreateScope();
        var refundUow = refundScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var refund = await refundUow.Request(new CreatePaymentRefundRequest
        {
            ClientSn = clientSn,
            Amount = 4m,
        });
        await refundUow.SaveChanges();

        refund.Status.ShouldBe(PaymentRefundStatusEnum.Succeeded);
        refund.Amount.ShouldBe(4m);
        await TestExtensions.WriteBusinessEvidence(nameof(CreateRefundServiceShouldWork), new
        {
            clientSn, refund.RefundRequestNo, refund.Amount, status = refund.Status.Name
        });
    }

    [Fact]
    public async Task SyncPaymentServiceShouldWork()
    {
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 5m,
                Subject = "sync test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
            await uow.Request(new CompletePaymentRequest(clientSn, "tx-sync"));
            await uow.SaveChanges();
        }

        using var syncScope = ScopedService.CreateScope();
        var syncUow = syncScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = await syncUow.Request(new SyncPaymentRequest(clientSn));
        payment.Status.ShouldBe(PaymentStatusEnum.Succeeded);
    }

    [Fact]
    public async Task PaymentShouldBeTenantFiltered()
    {
        var tenantCode = $"tenant-{ObjectId.GenerateNewId()}";
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            uow.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantCode);
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 4m,
                Subject = "tenant test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
        }

        using var otherScope = ScopedService.CreateScope();
        var otherUow = otherScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        otherUow.ServiceProvider.GetRequiredService<ICurrentTenant>().Change($"other-{ObjectId.GenerateNewId()}");
        var payment = await otherUow.Request(new GetPaymentRequest(clientSn));
        payment.ShouldBeNull();
    }

    [Fact]
    public async Task PaymentTimeoutJobShouldCloseExpired()
    {
        string clientSn;
        DateTimeOffset? expireAt;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 6m,
                Subject = "timeout test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            expireAt = result.Payment.ExpireAt;
            await uow.SaveChanges();
        }

        expireAt.ShouldNotBeNull();
        expireAt.Value.ShouldBeLessThanOrEqualTo(DateTimeOffset.UtcNow);

        await Task.Delay(100);

        using var jobScope = ScopedService.CreateScope();
        var job = new PaymentTimeoutJob(jobScope.ServiceProvider, "*/10 * * * * *");
        await job.Run(jobScope.ServiceProvider, CancellationToken.None);

        using var verifyScope = ScopedService.CreateScope();
        var verifyUow = verifyScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = await verifyUow.Request(new GetPaymentRequest(clientSn));
        payment!.Status.ShouldBe(PaymentStatusEnum.Closed);
    }

    [Fact]
    public void ClosedPaymentShouldAcceptSucceeded()
    {
        var payment = new Payment(new CreatePaymentRequest { Amount = 5m, Subject = "closed then paid" }, $"PAY{ObjectId.GenerateNewId()}", new PaymentsModuleOptions());
        payment.MarkPaying("prepay");
        payment.MarkClosed();
        payment.MarkSucceeded("tx-late");
        payment.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        payment.TransactionId.ShouldBe("tx-late");
    }

    [Fact]
    public async Task CompletePaymentAfterCloseShouldSucceed()
    {
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                Amount = 7m,
                Subject = "close then complete",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
        }

        using (var closeScope = ScopedService.CreateScope())
        {
            var closeUow = closeScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await closeUow.Request(new ClosePaymentRequest(clientSn));
            await closeUow.SaveChanges();
        }

        using (var completeScope = ScopedService.CreateScope())
        {
            var completeUow = completeScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var completed = await completeUow.Request(new CompletePaymentRequest(clientSn, "tx-after-close"));
            await completeUow.SaveChanges();
            completed.Status.ShouldBe(PaymentStatusEnum.Succeeded);
            completed.TransactionId.ShouldBe("tx-after-close");
        }

        using var verifyScope = ScopedService.CreateScope();
        var verifyUow = verifyScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = await verifyUow.Request(new GetPaymentRequest(clientSn));
        payment!.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        payment.TransactionId.ShouldBe("tx-after-close");
    }
}
