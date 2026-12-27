using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Requests;
using Geex.Extensions.Payments.Core.Handlers;
using Geex.Extensions.Payments.Core.Jobs;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public partial class PaymentsLifecycleTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task InterruptedRefundOnlySendsOneUnsubmittedReservation(bool beforeSend, bool dollarPrefixed)
    {
        var sn = await Paid();
        var request = new CreatePaymentRefundRequest
        {
            ClientSn = sn, Revision = (await Read(sn)).Revision, RefundRequestNo = NextNo(), Amount = 7m
        };
        await Should.ThrowAsync<TimeoutException>(() => Refund(request, new Channel { Timeout = true }));
        using var check = ScopedService.CreateScope();
        var rows = check.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<PaymentRefund>();
        var original = await rows.Find(x => x.RefundRequestNo == request.RefundRequestNo).SingleAsync();
        // 模拟进程停在登记提交后/取得发送权前的持久化快照. 另一分支保留实际超时状态.
        if (beforeSend)
        {
            if (dollarPrefixed)
                request = request with { RefundRequestNo = "$" + request.RefundRequestNo[1..] };
            await rows.UpdateOneAsync(x => x.Id == original.Id, Builders<PaymentRefund>.Update
                .Set("Dispatch", new BsonDocument())
                .Set(x => x.RefundRequestNo, request.RefundRequestNo));
        }
        var channel = new Channel { InitialRefundState = PaymentRefundStatusEnum.Succeeded };
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readers = 0;
        async Task<string> Sync()
        {
            using var scope = ScopedService.CreateScope();
            var handler = WithChannel(scope, channel);
            var no = request.RefundRequestNo;
            var refund = (await handler.Handle(new GetPaymentRefundRequest(no), default)).ShouldNotBeNull();
            if (Interlocked.Increment(ref readers) == 2) ready.SetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var result = await handler.Handle(new SyncPaymentRefundRequest(no, refund.Id), default);
            await handler.Uow.SaveChanges();
            result.Id.ShouldBe(original.Id);
            return result.Status.Name;
        }

        var results = await Task.WhenAll(Sync(), Sync());
        var saved = await rows.Find(x => x.RefundRequestNo == request.RefundRequestNo).SingleAsync();
        var replay = await Refund(request, channel);
        var payment = await Read(sn);
        await TestExtensions.WriteBusinessEvidence(nameof(InterruptedRefundOnlySendsOneUnsubmittedReservation), new
        {
            beforeSend, sn, request.RefundRequestNo, original.Id, results, channel.Refunds, saved = saved.Status.Name,
            replay = replay.Status.Name, payment.RefundedAmount, payment.ReservedRefundAmount, payment.RemainingRefundableAmount
        });
        channel.Refunds.ShouldBe(beforeSend ? 1 : 0);
        saved.Id.ShouldBe(original.Id);
        saved.Status.ShouldBe(beforeSend ? PaymentRefundStatusEnum.Succeeded : PaymentRefundStatusEnum.Processing);
        replay.Status.ShouldBe(saved.Status);
        payment.RefundedAmount.ShouldBe(beforeSend ? 7m : 0m);
        payment.ReservedRefundAmount.ShouldBe(beforeSend ? 0m : 7m);
        payment.RemainingRefundableAmount.ShouldBe(3m);
    }

    [Fact]
    public async Task PendingPaymentWithReceiptCannotBeSentAgainAfterAnotherQuery()
    {
        var request = Charge();
        await Should.ThrowAsync<TimeoutException>(() => Start(request, new Channel { Timeout = true }));
        using var setup = ScopedService.CreateScope();
        var rows = setup.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<Payment>();
        var original = await rows.Find(x => x.RequestNo == request.RequestNo).SingleAsync();
        await rows.UpdateOneAsync(x => x.Id == original.Id,
            Builders<Payment>.Update.Set("Dispatch.StartedAt", DateTimeOffset.UtcNow.AddMinutes(-10)));

        foreach (var receipt in new[]
                 {
                     new PaymentQueryResult { Status = PaymentStatusEnum.Pending, TradeNo = "channel-order" },
                     new PaymentQueryResult { ConfirmedNotDelivered = true }
                 })
        {
            using var scope = ScopedService.CreateScope();
            var channel = new Channel { Receipt = receipt };
            var handler = WithChannel(scope, channel);
            await handler.Handle(new SyncPaymentRequest(original.ClientSn), default);
            await handler.Uow.SaveChanges();
            channel.Charges.ShouldBe(0);
        }
        (await Read(original.ClientSn)).Status.ShouldBe(PaymentStatusEnum.Pending);
    }

    [Fact]
    public async Task PendingRefundWithReceiptCannotBeSentAgainAfterAnotherQuery()
    {
        var sn = await Paid();
        var request = new CreatePaymentRefundRequest
        {
            ClientSn = sn, Revision = (await Read(sn)).Revision, RefundRequestNo = NextNo(), Amount = 4m
        };
        await Should.ThrowAsync<TimeoutException>(() => Refund(request, new Channel { Timeout = true }));
        using var setup = ScopedService.CreateScope();
        var rows = setup.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<PaymentRefund>();
        var original = await rows.Find(x => x.RefundRequestNo == request.RefundRequestNo).SingleAsync();
        await rows.UpdateOneAsync(x => x.Id == original.Id,
            Builders<PaymentRefund>.Update.Set("Dispatch.StartedAt", DateTimeOffset.UtcNow.AddMinutes(-10)));

        foreach (var receipt in new[]
                 {
                     new PaymentRefundResult { Status = PaymentRefundStatusEnum.Pending, RefundTradeNo = "channel-refund" },
                     new PaymentRefundResult { Status = PaymentRefundStatusEnum.Pending, ConfirmedNotDelivered = true }
                 })
        {
            using var scope = ScopedService.CreateScope();
            var channel = new Channel { QueryRefund = () => Task.FromResult(receipt) };
            var handler = WithChannel(scope, channel);
            await handler.Handle(new SyncPaymentRefundRequest(request.RefundRequestNo, original.Id), default);
            await handler.Uow.SaveChanges();
            channel.Refunds.ShouldBe(0);
        }
        (await Read(sn)).ReservedRefundAmount.ShouldBe(4m);
        (await rows.Find(x => x.Id == original.Id).SingleAsync()).RefundTradeNo.ShouldBe("channel-refund");
    }

    [Fact]
    public async Task InconsistentConfirmationCannotReleaseAReview()
    {
        using var setup = ScopedService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = (Payment)(await work.Request(Charge())).Payment;
        payment.MarkClosed();
        await work.SaveChanges();
        await work.Request(new CompletePaymentRequest(payment.ClientSn, "late"));
        await work.SaveChanges();

        using var scope = ScopedService.CreateScope();
        var handler = WithChannel(scope, new Channel
        {
            Receipt = new PaymentQueryResult
            {
                Status = PaymentStatusEnum.Succeeded, TransactionId = "late", ConfirmedNotDelivered = true
            }
        });
        await Should.ThrowAsync<BusinessException>(() => handler.Handle(new ConfirmPaymentReviewRequest(payment.ClientSn, payment.Revision), default));
        (await Read(payment.ClientSn)).Status.ShouldBe(PaymentStatusEnum.ReviewRequired);
    }

    [Theory]
    [InlineData("not-delivered", 1)]
    [InlineData("ambiguous", 0)]
    [InlineData("in-flight", 0)]
    [InlineData("contradiction", 0)]
    [InlineData("legacy", 0)]
    [InlineData("receipt", 0)]
    public async Task ResumeOnlyAfterUnambiguousChannelConfirmation(string scenario, int expected)
    {
        var sn = await Paid();
        var request = new CreatePaymentRefundRequest
        {
            ClientSn = sn, Revision = (await Read(sn)).Revision, RefundRequestNo = NextNo(), Amount = 7m
        };
        await Should.ThrowAsync<TimeoutException>(() => Refund(request, new Channel { Timeout = true }));
        using var check = ScopedService.CreateScope();
        var rows = check.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<PaymentRefund>();
        var original = await rows.Find(x => x.RefundRequestNo == request.RefundRequestNo).SingleAsync();
        if (scenario != "in-flight")
            await rows.UpdateOneAsync(x => x.Id == original.Id, scenario == "legacy"
                ? Builders<PaymentRefund>.Update.Unset("Dispatch")
                : Builders<PaymentRefund>.Update.Set("Dispatch.StartedAt", DateTimeOffset.UtcNow.AddMinutes(-10)));

        var bothQueries = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queries = 0;
        var channel = new Channel
        {
            InitialRefundState = PaymentRefundStatusEnum.Succeeded,
            QueryRefund = async () =>
            {
                if (Interlocked.Increment(ref queries) == 2)
                {
                    if (scenario == "receipt")
                    {
                        using var receipt = ScopedService.CreateScope();
                        var work = receipt.ServiceProvider.GetRequiredService<IUnitOfWork>();
                        await work.Request(new CompletePaymentRefundRequest(request.RefundRequestNo, "settled"));
                        await work.SaveChanges();
                    }
                    bothQueries.SetResult();
                }
                await bothQueries.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return new PaymentRefundResult
                {
                    Status = PaymentRefundStatusEnum.Pending, ConfirmedNotDelivered = scenario != "ambiguous",
                    RefundTradeNo = scenario == "contradiction" ? "already-received" : null
                };
            }
        };
        async Task<string> Sync()
        {
            using var scope = ScopedService.CreateScope();
            var handler = WithChannel(scope, channel);
            var result = await handler.Handle(new SyncPaymentRefundRequest(request.RefundRequestNo, original.Id), default);
            await handler.Uow.SaveChanges();
            return result.Id;
        }
        var ids = await Task.WhenAll(Sync(), Sync());
        ids.ShouldAllBe(x => x == original.Id);
        var payment = await Read(sn);
        var settled = expected == 1 || scenario == "receipt";
        var saved = await rows.Find(x => x.ClientSn == sn).SingleAsync();
        await TestExtensions.WriteBusinessEvidence(nameof(ResumeOnlyAfterUnambiguousChannelConfirmation), new
        {
            scenario, original.Id, original.RefundRequestNo, queries, channel.Refunds, saved = saved.Status.Name,
            payment.ReservedRefundAmount, payment.RefundedAmount, payment.RemainingRefundableAmount
        });
        queries.ShouldBe(2);
        channel.Refunds.ShouldBe(expected);
        saved.Id.ShouldBe(original.Id);
        saved.Amount.ShouldBe(7m);
        saved.Status.ShouldBe(settled ? PaymentRefundStatusEnum.Succeeded : PaymentRefundStatusEnum.Processing);
        payment.ReservedRefundAmount.ShouldBe(settled ? 0m : 7m);
        payment.RefundedAmount.ShouldBe(settled ? 7m : 0m);
        payment.RemainingRefundableAmount.ShouldBe(3m);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmedUndeliveredPaymentNeverRecreatesThePayersScannedCode(bool scanned)
    {
        var request = scanned ? Charge() with { Channel = PaymentChannelEnum.Pay, AuthCode = NextNo() } : Charge();
        await Should.ThrowAsync<TimeoutException>(() => Start(request, new Channel { Timeout = true }));
        using var scope = ScopedService.CreateScope();
        var rows = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<Payment>();
        var payment = await rows.Find(x => x.RequestNo == request.RequestNo).SingleAsync();
        await rows.UpdateOneAsync(x => x.Id == payment.Id,
            Builders<Payment>.Update.Set("Dispatch.StartedAt", DateTimeOffset.UtcNow.AddMinutes(-10)));
        var channel = new Channel { Receipt = new PaymentQueryResult { ConfirmedNotDelivered = true } };
        var handler = WithChannel(scope, channel);
        var result = await handler.Handle(new SyncPaymentRequest(payment.ClientSn), default);
        await handler.Uow.SaveChanges();
        channel.Charges.ShouldBe(scanned ? 0 : 1);
        var persisted = await Read(payment.ClientSn);
        persisted.Id.ShouldBe(payment.Id);
        persisted.Status.ShouldBe(scanned ? PaymentStatusEnum.Pending : PaymentStatusEnum.Paying);
        result.CodeUrl.ShouldBe(persisted.CodeUrl);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    public async Task ExpiredClaimOnlyClosesAfterChannelPermissionAndConfirmation(
        bool undelivered, bool canCancel, bool confirmed)
    {
        var payment = await ExpiredClaim();
        var channel = new Channel
        {
            Receipt = new PaymentQueryResult { ConfirmedNotDelivered = undelivered, CanCancel = canCancel },
            Cancellation = new PaymentProviderResult { Success = confirmed, ConfirmedRejected = !confirmed }
        };
        var closed = canCancel && confirmed;
        for (var pass = 1; pass <= 2; pass++)
        {
            using var scope = ScopedService.CreateScope();
            var handler = WithChannel(scope, channel);
            if (canCancel && !confirmed)
                await Should.ThrowAsync<BusinessException>(() => handler.ResolveExpired(payment.ClientSn, default));
            else
            {
                await handler.ResolveExpired(payment.ClientSn, default);
                await handler.Uow.SaveChanges();
            }
            var saved = await Read(payment.ClientSn);
            saved.Id.ShouldBe(payment.Id);
            saved.Status.ShouldBe(closed ? PaymentStatusEnum.Closed : PaymentStatusEnum.Pending);
            channel.Queries.ShouldBe(closed ? 1 : pass);
            channel.Cancels.ShouldBe(canCancel ? (confirmed ? 1 : pass) : 0);
            channel.Charges.ShouldBe(0);
        }

        if (!closed) return;
        using var late = ScopedService.CreateScope();
        var work = late.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await work.Request(new CompletePaymentRequest(payment.ClientSn, "late-confirmation"));
        await work.SaveChanges();
        (await Read(payment.ClientSn)).Status.ShouldBe(PaymentStatusEnum.ReviewRequired);
    }

    [Theory]
    [InlineData("succeeded")]
    [InlineData("paying")]
    [InlineData("trade")]
    [InlineData("transaction")]
    [InlineData("stored")]
    public async Task ContradictoryNonDeliveryCannotAuthorizeExpiryCancellation(string evidence)
    {
        var payment = await ExpiredClaim();
        if (evidence == "stored")
        {
            using var existing = ScopedService.CreateScope();
            var rows = existing.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<Payment>();
            var update = await rows.UpdateOneAsync(x => x.Id == payment.Id, Builders<Payment>.Update.Set(x => x.TradeNo, "known"));
            update.ModifiedCount.ShouldBe(1);
        }
        var channel = new Channel
        {
            Receipt = new PaymentQueryResult
            {
                ConfirmedNotDelivered = true, CanCancel = true,
                Status = evidence switch
                {
                    "succeeded" => PaymentStatusEnum.Succeeded,
                    "paying" => PaymentStatusEnum.Paying,
                    _ => PaymentStatusEnum.Pending
                },
                TradeNo = evidence == "trade" ? "trade" : null,
                TransactionId = evidence == "transaction" ? "debit" : null
            }
        };
        using var scope = ScopedService.CreateScope();
        var handler = WithChannel(scope, channel);
        await handler.ResolveExpired(payment.ClientSn, default);
        await handler.Uow.SaveChanges();
        channel.Queries.ShouldBe(1);
        channel.Cancels.ShouldBe(0);
        channel.Charges.ShouldBe(0);
        (await Read(payment.ClientSn)).Status.ShouldBe(PaymentStatusEnum.Pending);
    }

    private async Task<Payment> ExpiredClaim()
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Virtual },
            NextNo(), new PaymentsModuleOptions { PaymentExpireMinutes = 0 }, work);
        await work.SaveChanges();
        var rows = work.DbContext.Collection<Payment>();
        var updated = await rows.UpdateOneAsync(x => x.Id == payment.Id, Builders<Payment>.Update
            .Set("Dispatch.StartedAt", DateTimeOffset.UtcNow.AddMinutes(-10)).Set("Dispatch.ManagedByOrder", true));
        updated.ModifiedCount.ShouldBe(1);
        return payment;
    }

    [Fact]
    public async Task ExpiredFirstClaimClosesWithoutSending()
    {
        using var scope = ScopedService.CreateScope();
        var channel = new Channel();
        var handler = ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider,
            (IEnumerable<IPaymentProvider>)[channel],
            new PaymentsModuleOptions { UseVirtualTransaction = true, PaymentExpireMinutes = 0 });
        var request = Charge();
        var result = await handler.Handle(request, default);
        await handler.Uow.SaveChanges();
        channel.Charges.ShouldBe(0);
        result.Payment.Status.ShouldBe(PaymentStatusEnum.Closed);
        (await Read(result.Payment.ClientSn)).Status.ShouldBe(PaymentStatusEnum.Closed);
        (await Start(request, channel)).Payment.Id.ShouldBe(result.Payment.Id);
        channel.Charges.ShouldBe(0);
    }

    [Theory]
    [InlineData("job")]
    [InlineData("sync")]
    [InlineData("claimed")]
    [InlineData("legacy")]
    [InlineData("receipt")]
    public async Task ExpiredPrepayRequiresProofBeforeLocalClosure(string scenario)
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.FromValue("OfflineChannel") },
            NextNo(), new PaymentsModuleOptions { PaymentExpireMinutes = 0 }, work);
        await work.SaveChanges();
        var rows = work.DbContext.Collection<Payment>();
        if (scenario != "legacy")
        {
            var dispatch = new BsonDocument("ManagedByOrder", true);
            var update = Builders<Payment>.Update.Set("Dispatch", dispatch);
            if (scenario == "claimed") update = Builders<Payment>.Update.Set("Dispatch.StartedAt", DateTimeOffset.UtcNow.AddMinutes(-10));
            if (scenario == "receipt") update = update.Set(x => x.TradeNo, "seen");
            await rows.UpdateOneAsync(x => x.Id == payment.Id, update);
        }

        using var next = ScopedService.CreateScope();
        if (scenario == "sync")
        {
            var handler = WithChannel(next, new Channel());
            await handler.Handle(new SyncPaymentRequest(payment.ClientSn), default);
            await handler.Uow.SaveChanges();
        }
        else
            await new PaymentTimeoutJob(next.ServiceProvider, "*/10 * * * * *").Run(next.ServiceProvider, default);

        var saved = await rows.Find(x => x.Id == payment.Id).SingleAsync();
        saved.Status.ShouldBe(scenario is "job" or "sync" ? PaymentStatusEnum.Closed : PaymentStatusEnum.Pending);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedPrepayKeepsItsOriginalNumberAndOnlyResumesBeforeSend(bool beforeSend)
    {
        var request = Charge();
        await Should.ThrowAsync<TimeoutException>(() => Start(request, new Channel { Timeout = true }));
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var rows = work.DbContext.Collection<Payment>();
        var payment = await rows.Find(x => x.RequestNo == request.RequestNo).SingleAsync();
        if (beforeSend)
            await rows.UpdateOneAsync(x => x.Id == payment.Id, Builders<Payment>.Update.Set("Dispatch", new BsonDocument()));
        var channel = new Channel { Receipt = new PaymentQueryResult { Status = PaymentStatusEnum.Pending } };
        var handler = WithChannel(scope, channel);
        var result = await handler.Handle(new SyncPaymentRequest(payment.ClientSn), default);
        await handler.Uow.SaveChanges();
        var replay = await Start(request, channel);
        channel.Charges.ShouldBe(beforeSend ? 1 : 0);
        result.Id.ShouldBe(payment.Id);
        replay.Payment.Id.ShouldBe(payment.Id);
        replay.Prepay.CodeUrl.ShouldBe(beforeSend ? $"mock://{payment.ClientSn}" : null);
    }
}
