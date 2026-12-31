using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Handlers;
using Geex.Extensions.Payments.Core.Jobs;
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
            RequestNo = ObjectId.GenerateNewId().ToString(),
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
                RequestNo = ObjectId.GenerateNewId().ToString(),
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
        string revision;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                RequestNo = ObjectId.GenerateNewId().ToString(),
                Amount = 2m,
                Subject = "close test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
            revision = result.Payment.Revision;
        }

        using var closeScope = ScopedService.CreateScope();
        var closeUow = closeScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var closed = await closeUow.Request(new ClosePaymentRequest(clientSn, revision));
        await closeUow.SaveChanges();
        closed.Status.ShouldBe(PaymentStatusEnum.Closed);
        closed.RemainingRefundableAmount.ShouldBe(0m);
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
                RequestNo = ObjectId.GenerateNewId().ToString(),
                Amount = 3m,
                Subject = "callback test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
        }

        using (var callbackScope = ScopedService.CreateScope())
        {
            var callbackUow = callbackScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var waiting = await callbackUow.Request(new GetPaymentRequest(clientSn));
            waiting!.Status.ShouldBe(PaymentStatusEnum.Paying);
            await RunPaymentTimeoutJob();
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
                RequestNo = ObjectId.GenerateNewId().ToString(),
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
            Revision = (await refundUow.Request(new GetPaymentRequest(clientSn)))!.Revision,
            RefundRequestNo = Guid.NewGuid().ToString("N")[..20],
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
                RequestNo = ObjectId.GenerateNewId().ToString(),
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
                RequestNo = ObjectId.GenerateNewId().ToString(),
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

    private async Task RunPaymentTimeoutJob()
    {
        using var scope = ScopedService.CreateScope();
        var job = new PaymentTimeoutJob(scope.ServiceProvider, "*/10 * * * * *");
        await job.Run(scope.ServiceProvider, CancellationToken.None);
    }

    [Fact]
    public async Task PaymentTimeoutCannotCloseAnExpiredChargeWithoutChannelConfirmation()
    {
        using var scope = ScopedService.CreateScope();
        var tenant = ObjectId.GenerateNewId().ToString();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var sn = ObjectId.GenerateNewId().ToString();
        var pending = new Extensions.Payments.Core.Entities.Payment(new CreatePaymentRequest
        {
            RequestNo = sn, Amount = 5m, Subject = "Unknown",
            Provider = PaymentProviderEnum.FromValue("UnavailableChannel")
        }, sn, new PaymentsModuleOptions { PaymentExpireMinutes = 0 }, work);
        pending.MarkPaying("existing");
        var valid = await ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider,
            new PaymentsModuleOptions { UseVirtualTransaction = true, PaymentExpireMinutes = 0 })
            .Handle(new CreatePaymentRequest { RequestNo = sn + "-ok", Subject = "Other", Amount = 4m }, default);
        await work.SaveChanges();

        await RunPaymentTimeoutJob();

        using var verify = scope.ServiceProvider.CreateScope();
        using var sameTenant = verify.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var original = await verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRequest(sn));
        original!.Status.ShouldBe(PaymentStatusEnum.Paying);
        original.PrepayId.ShouldBe("existing");
        var closed = await verify.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRequest(valid.Payment.ClientSn));
        closed!.Status.ShouldBe(PaymentStatusEnum.Closed);
        using var other = scope.ServiceProvider.CreateScope();
        (await other.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRequest(sn))).ShouldBeNull();
    }

    [Fact]
    public async Task PaymentTimeoutContinuesPastTwoShrinkingPages()
    {
        var tenant = ObjectId.GenerateNewId().ToString();
        using var current = ScopedService.GetRequiredService<ICurrentTenant>().Change(tenant);
        var options = new PaymentsModuleOptions { UseVirtualTransaction = true, PaymentExpireMinutes = 0 };
        using (var setup = ScopedService.CreateScope())
        {
            var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
            for (var index = 0; index < 401; index++)
            {
                var sn = ObjectId.GenerateNewId().ToString();
                _ = new Extensions.Payments.Core.Entities.Payment(new CreatePaymentRequest
                {
                    RequestNo = sn, Amount = 1m, Subject = tenant
                }, sn, options, work);
            }
            await work.SaveChanges();
        }

        var job = new PaymentTimeoutJob(ScopedService, "*/10 * * * * *");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job.Run(ScopedService, new CancellationToken(true)));
        await job.Run(ScopedService, default);

        using var check = ScopedService.CreateScope();
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Extensions.Payments.Core.Entities.Payment>()
            .Count(x => x.Subject == tenant && x.Status == PaymentStatusEnum.Closed).ShouldBe(401);
    }

    [Fact]
    public async Task PaymentTimeoutJobShouldCloseExpired()
    {
        string clientSn;
        DateTimeOffset? expireAt;
        using (var scope = ScopedService.CreateScope())
        {
            var handler = ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider,
                new PaymentsModuleOptions { UseVirtualTransaction = true, PaymentExpireMinutes = 0 });
            var result = await handler.Handle(new CreatePaymentRequest
            {
                RequestNo = ObjectId.GenerateNewId().ToString(),
                Amount = 6m,
                Subject = "timeout test",
                Channel = PaymentChannelEnum.Precreate,
            }, default);
            clientSn = result.Payment.ClientSn;
            expireAt = result.Payment.ExpireAt;
            await handler.Uow.SaveChanges();
        }

        expireAt.ShouldNotBeNull();
        expireAt.Value.ShouldBeLessThanOrEqualTo(DateTimeOffset.UtcNow);

        await RunPaymentTimeoutJob();

        using var verifyScope = ScopedService.CreateScope();
        var verifyUow = verifyScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = await verifyUow.Request(new GetPaymentRequest(clientSn));
        payment!.Status.ShouldBe(PaymentStatusEnum.Closed);
    }
}
