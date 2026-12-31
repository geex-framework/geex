using Autofac;
using Geex.Extensions.Identity.Core.Entities;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Mocking;
using Geex.Extensions.Mocking.Core.Decorators;
using Geex.Extensions.Mocking.Core.Entities;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Core.Handlers;
using Geex.Extensions.Payments.Core.Migrations;
using Geex.Extensions.Payments.Events;
using Geex.Extensions.Payments.Infrastructure;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Entities.Exceptions;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public partial class PaymentsLifecycleTests
{
    [Fact]
    public async Task ARejectedPaymentReceiptWithoutTransactionsAlsoPreventsSavingTheBatch()
    {
        var original = (await Start(Charge(), new Channel())).Payment;
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.DbContext.SupportTransaction = false;

        await Should.ThrowAsync<InvalidOperationException>(() =>
            work.Request(new CompletePaymentRequest(original.ClientSn, "receipt")));
        work.DbContext.Session.IsInTransaction.ShouldBeFalse();
        await Should.ThrowAsync<InvalidOperationException>(() => work.SaveChanges());

        var saved = await Read(original.ClientSn);
        saved.Status.ShouldBe(original.Status);
        saved.Revision.ShouldBe(original.Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaymentReplayChecksLocalChangesAgainstTheCommittedRevision(bool pending)
    {
        var request = Charge();
        var first = await Start(request, new Channel());
        var sn = first.Payment.ClientSn;
        using var scope = ScopedService.CreateScope();
        var channel = new Channel();
        var handler = WithChannel(scope, channel);
        var stale = (Payment)(await handler.Uow.Request(new GetPaymentRequest(sn)))!;
        if (pending) stale.MarkRevisionChanged();
        using (var other = ScopedService.CreateScope())
        {
            var winner = other.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await winner.Request(new CompletePaymentRequest(sn, "winner"));
            await winner.SaveChanges();
        }

        if (pending)
        {
            await Should.ThrowAsync<RevisionConflictException>(() => handler.Handle(request, default));
            await Should.ThrowAsync<RevisionConflictException>(() => handler.Uow.SaveChanges());
        }
        else
        {
            var result = await handler.Handle(request, default);
            result.Payment.Status.ShouldBe(PaymentStatusEnum.Succeeded);
            result.Payment.Revision.ShouldNotBe(stale.Revision);
            (await handler.Uow.Request(new GetPaymentRequest(sn)))!.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        }
        channel.Charges.ShouldBe(0);
        (await Read(sn)).TransactionId.ShouldBe("winner");
    }

    [Fact]
    public async Task PaymentReplayPreservesAnUncommittedLocalResult()
    {
        var request = Charge();
        var sn = (await Start(request, new Channel())).Payment.ClientSn;
        using var scope = ScopedService.CreateScope();
        var channel = new Channel();
        var handler = WithChannel(scope, channel);
        var local = (Payment)(await handler.Uow.Request(new GetPaymentRequest(sn)))!;
        local.MarkClosed();
        (await handler.Handle(request, default)).Payment.ShouldBeSameAs(local);
        await handler.Uow.SaveChanges();
        (await Read(sn)).Status.ShouldBe(PaymentStatusEnum.Closed);
        channel.Charges.ShouldBe(0);
    }

    [Fact]
    public async Task DollarPrefixedRefundRequestSettlesOnceAndReplaysByOriginalNumber()
    {
        var clientSn = await Paid();
        var refundRequestNo = "$R" + NextNo()[..16];
        var request = new { clientSn, refundRequestNo, revision = (await Read(clientSn)).Revision, amount = 7m };
        const string operation = """
            mutation($request: CreatePaymentRefundRequest!) {
              createPaymentRefund(request: $request) { id refundRequestNo status }
            }
            """;
        using var client = SuperAdminClient;
        var (first, _) = await client.PostGqlRequest(operation, new { request }, ignoreError: true);
        var payment = await Read(clientSn);
        await TestExtensions.WriteBusinessEvidence(nameof(DollarPrefixedRefundRequestSettlesOnceAndReplaysByOriginalNumber),
            new { request, first, payment.ReservedRefundAmount, payment.RefundedAmount, payment.RemainingRefundableAmount });
        first["errors"].ShouldBeNull();
        var refund = first["data"]!["createPaymentRefund"]!;
        refund["refundRequestNo"]!.GetValue<string>().ShouldBe(refundRequestNo);
        refund["status"]!.GetValue<string>().ShouldBe(PaymentRefundStatusEnum.Succeeded.Name);
        payment.ReservedRefundAmount.ShouldBe(0m);
        payment.RefundedAmount.ShouldBe(7m);

        var (retry, _) = await client.PostGqlRequest(operation, new { request });
        JsonNode.DeepEquals(retry["data"]!["createPaymentRefund"], refund).ShouldBeTrue();
        var after = await Read(clientSn);
        after.Revision.ShouldBe(payment.Revision);
        after.RemainingRefundableAmount.ShouldBe(3m);
    }

    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(false, -1, false)]
    [InlineData(true, 0, false)]
    [InlineData(true, 11, false)]
    [InlineData(true, 8, false)]
    [InlineData(true, 0, true)]
    [InlineData(false, 0, true)]
    public async Task InvalidAmountReleasesOnlyANewRequestNumber(bool refund, int amount, bool replay)
    {
        var request = Charge() with { Provider = PaymentProviderEnum.Virtual };
        var sn = await Paid(request: request);
        var no = NextNo();
        using var client = SuperAdminClient;
        const string createRefund = "mutation($request: CreatePaymentRefundRequest!) { createPaymentRefund(request:$request) { id } }";
        if (refund)
        {
            var initial = new { refundRequestNo = replay ? no : NextNo(), clientSn = sn, revision = (await Read(sn)).Revision, amount = 3 };
            await client.PostGqlRequest(createRefund, new { request = initial });
        }
        else if (replay) no = request.RequestNo;

        var before = await Read(sn);
        var (response, _) = refund
            ? await client.PostGqlRequest(createRefund,
                new { request = new { refundRequestNo = no, clientSn = sn, revision = before.Revision, amount } }, ignoreError: true)
            : await client.PostGqlRequest("mutation($request: CreatePaymentRequest!) { createPayment(request:$request) { payment { id } } }",
                new { request = new { requestNo = no, provider = "Virtual", subject = request.Subject, amount } }, ignoreError: true);
        var extensions = response["errors"]![0]!["extensions"]!;
        (extensions["unregisteredRequestNo"]?.GetValue<string>()).ShouldBe(replay ? null : no);
        if (!replay)
            extensions["code"]!.GetValue<string>().ShouldBe(amount == 8 ? "Conflict" : "VALIDATION_ERROR");
        (await Read(sn)).Revision.ShouldBe(before.Revision);
        using var check = ScopedService.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        reader.Query<Payment>().Any(x => x.RequestNo == no).ShouldBe(replay && !refund);
        reader.Query<PaymentRefund>().Any(x => x.RefundRequestNo == no).ShouldBe(replay && refund);
    }

    [Fact]
    public async Task StaleRefundQuoteIdentifiesOnlyTheUnregisteredRequest()
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = new Payment(Charge(), NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkSucceeded("trade");
        await work.SaveChanges();
        var no = NextNo();
        using var client = SuperAdminClient;
        var (response, _) = await client.PostGqlRequest(
            "mutation($request: CreatePaymentRefundRequest!) { createPaymentRefund(request:$request) { id } }",
            new { request = new { refundRequestNo = no, clientSn = payment.ClientSn, revision = "outdated", amount = 1m } }, ignoreError: true);
        var error = response["errors"]![0]!["extensions"]!;
        error["code"]!.GetValue<string>().ShouldBe("Conflict");
        (error["unregisteredRequestNo"]?.GetValue<string>()).ShouldBe(no);
        (await Read(payment.ClientSn)).ReservedRefundAmount.ShouldBe(0m);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedAmountIdentifiesTheUnregisteredAttempt(bool refund)
    {
        using var client = SuperAdminClient;
        var no = NextNo();
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba }, NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkSucceeded("trade");
        await work.SaveChanges();
        var (response, _) = refund
            ? await client.PostGqlRequest("mutation($request: CreatePaymentRefundRequest!) { createPaymentRefund(request:$request) { id } }",
                new { request = new { refundRequestNo = no, clientSn = payment.ClientSn, revision = payment.Revision, amount = 1.005m } }, ignoreError: true)
            : await client.PostGqlRequest("mutation($request: CreatePaymentRequest!) { createPayment(request:$request) { payment { id } } }",
                new { request = new { requestNo = no, provider = "Shouqianba", subject = "Decimals", amount = 1.005m } }, ignoreError: true);
        var extensions = response["errors"]![0]!["extensions"]!;
        extensions["code"]!.GetValue<string>().ShouldBe("VALIDATION_ERROR");
        (extensions["unregisteredRequestNo"]?.GetValue<string>()).ShouldBe(no);
        using var check = ScopedService.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        reader.Query<Payment>().Any(x => x.RequestNo == no).ShouldBeFalse();
        reader.Query<PaymentRefund>().Any(x => x.RefundRequestNo == no).ShouldBeFalse();
        (await Read(payment.ClientSn)).ReservedRefundAmount.ShouldBe(0m);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task RefundReplayPreservesPendingSettlement(bool succeeded, bool commit)
    {
        var (clientSn, requestNo) = await Reserve();
        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = requestNo, Amount = 7m };
        var expected = succeeded ? PaymentRefundStatusEnum.Succeeded : PaymentRefundStatusEnum.Failed;
        var channel = new Channel { RefundState = expected };
        using var scope = ScopedService.CreateScope();
        var handler = WithChannel(scope, channel);
        var work = handler.Uow;
        var synced = await handler.Handle(new SyncPaymentRefundRequest(requestNo), default);
        var replay = await handler.Handle(request, default);
        var events = work.DbContext.DomainEvents;
        events.OfType<PaymentRefundSucceededEvent>().Count().ShouldBe(succeeded ? 1 : 0);
        events.OfType<PaymentRefundFailedEvent>().Count().ShouldBe(succeeded ? 0 : 1);
        if (commit) await work.SaveChanges();
        else await work.DbContext.AbortTransactionAsync();

        using var check = ScopedService.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var refund = (await reader.Request(new GetPaymentRefundRequest(requestNo))).ShouldNotBeNull();
        var payment = (await reader.Request(new GetPaymentRequest(clientSn))).ShouldNotBeNull();
        await TestExtensions.WriteBusinessEvidence(nameof(RefundReplayPreservesPendingSettlement), new
        {
            clientSn, requestNo, succeeded, commit, channel.Refunds, replay = replay.Status.Name, saved = refund.Status.Name,
            payment.ReservedRefundAmount, payment.RefundedAmount, payment.RemainingRefundableAmount
        });
        refund.Status.ShouldBe(commit ? expected : PaymentRefundStatusEnum.Processing);
        payment.ReservedRefundAmount.ShouldBe(commit ? 0m : 7m);
        payment.RefundedAmount.ShouldBe(commit && succeeded ? 7m : 0m);
        payment.RemainingRefundableAmount.ShouldBe(commit && !succeeded ? 10m : 3m);
        channel.Refunds.ShouldBe(0);
        replay.Status.ShouldBe(expected);
        replay.ShouldBeSameAs(synced);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewRefundWaitsForPaymentCommitWithoutConsumingTheRequest(bool intermediateSave)
    {
        var (clientSn, requestNo) = await Reserve();
        var original = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = requestNo, Amount = 7m };
        var next = original with { RefundRequestNo = NextNo(), Amount = 2m };
        var channel = new Channel { RefundState = PaymentRefundStatusEnum.Succeeded };
        using var scope = ScopedService.CreateScope();
        var handler = WithChannel(scope, channel);
        var work = handler.Uow;
        await using var transaction = intermediateSave ? work.DbContext.StartExplicitTransaction() : null;
        var synced = await handler.Handle(new SyncPaymentRefundRequest(requestNo), default);
        if (intermediateSave) await work.SaveChanges();

        var changed = await Should.ThrowAsync<BusinessException>(() => handler.Handle(original with { Amount = 2m }, default));
        changed.Message.ShouldContain("其他退款参数");
        var blocked = await Should.ThrowAsync<BusinessException>(() => handler.Handle(next, default));
        blocked.Message.ShouldContain("支付单有未提交的变更");
        channel.Refunds.ShouldBe(0);
        (await handler.Handle(original, default)).ShouldBeSameAs(synced);
        using (var check = ScopedService.CreateScope())
        {
            var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
            (await reader.Request(new GetPaymentRefundRequest(next.RefundRequestNo))).ShouldBeNull();
            var saved = (await reader.Request(new GetPaymentRequest(clientSn))).ShouldNotBeNull();
            saved.ReservedRefundAmount.ShouldBe(7m);
            saved.RefundedAmount.ShouldBe(0m);
        }

        if (intermediateSave) await work.DbContext.CommitExplicitTransaction();
        else await work.SaveChanges();
        next = next with { Revision = (await Read(clientSn)).Revision };
        var accepted = await handler.Handle(next, default);
        accepted.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        channel.Refunds.ShouldBe(1);
        var payment = (await work.Request(new GetPaymentRequest(clientSn))).ShouldNotBeNull();
        payment.ReservedRefundAmount.ShouldBe(2m);
        payment.RefundedAmount.ShouldBe(7m);
        var committed = await Read(clientSn);
        committed.RemainingRefundableAmount.ShouldBe(1m);
        await TestExtensions.WriteBusinessEvidence(nameof(NewRefundWaitsForPaymentCommitWithoutConsumingTheRequest), new
        {
            clientSn, requestNo, intermediateSave, rejected = blocked.Message, retry = next, accepted.Id,
            status = accepted.Status.Name, channel.Refunds, committed.RefundedAmount, committed.ReservedRefundAmount,
            committed.RemainingRefundableAmount
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefundReplayChecksLocalChangesAgainstTheCommittedRevision(bool pending)
    {
        var (clientSn, requestNo) = await Reserve();
        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = requestNo, Amount = 7m };
        using var scope = ScopedService.CreateScope();
        var channel = new Channel();
        var handler = WithChannel(scope, channel);
        var stale = (PaymentRefund)(await handler.Uow.Request(new GetPaymentRefundRequest(requestNo)))!;
        if (pending) stale.MarkRevisionChanged();
        using (var winner = ScopedService.CreateScope())
        {
            var work = winner.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await work.Request(new CompletePaymentRefundRequest(requestNo, "winner", ClientSn: clientSn));
            await work.SaveChanges();
        }

        if (pending)
        {
            var error = await Should.ThrowAsync<RevisionConflictException>(() => handler.Handle(request, default));
            error.EntityId.ShouldBe(stale.Id);
            error.ExpectedRevision.ShouldBe(stale.Revision);
            await Should.ThrowAsync<RevisionConflictException>(() => handler.Uow.SaveChanges());
        }
        else
        {
            var replay = await handler.Handle(request, default);
            replay.Id.ShouldBe(stale.Id);
            replay.Status.ShouldBe(PaymentRefundStatusEnum.Succeeded);
            replay.RefundTradeNo.ShouldBe("winner");
            await handler.Uow.SaveChanges();
        }
        channel.Refunds.ShouldBe(0);
        (await Read(clientSn)).RefundedAmount.ShouldBe(7m);
    }

    [Fact]
    public async Task NewRefundTimeoutInvalidatesOnlyTheReservedPayment()
    {
        var clientSn = await Paid();
        var otherSn = await Paid();
        using var scope = ScopedService.CreateScope();
        var channel = new Channel { Timeout = true };
        var handler = WithChannel(scope, channel);
        var work = handler.Uow;
        var other = (Payment)(await work.Request(new GetPaymentRequest(otherSn)))!;
        var before = other.Revision;
        other.MarkRevisionChanged();
        var lookup = new GetPaymentRequest(clientSn);
        (await work.Request(lookup))!.ReservedRefundAmount.ShouldBe(0m);
        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = NextNo(), Amount = 7m };
        await Should.ThrowAsync<TimeoutException>(() => handler.Handle(request, default));
        (await work.Request(lookup))!.ReservedRefundAmount.ShouldBe(7m);
        (await handler.Handle(request, default)).Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        channel.Refunds.ShouldBe(1);
        ((Payment)await Read(otherSn)).Revision.ShouldBe(before);
        await work.SaveChanges();
        ((Payment)await Read(otherSn)).Revision.ShouldNotBe(before);
        (await Read(clientSn)).RemainingRefundableAmount.ShouldBe(3m);
    }

    [Fact]
    public async Task GraphQlRefundSyncAndReplayReturnTheSameAttemptBeforeAndAfterReceipt()
    {
        var (clientSn, refundRequestNo) = await Reserve();
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var id = (await work.Request(new GetPaymentRefundRequest(refundRequestNo)))!.Id;
        using var client = SuperAdminClient;
        using var callback = AnonymousClient;
        const string operation = """
            mutation Refund($sync: SyncPaymentRefundRequest!, $retry: CreatePaymentRefundRequest!) {
              syncPaymentRefund(request: $sync) { id status }
              createPaymentRefund(request: $retry) { id status }
            }
            """;
        var variables = new
        {
            sync = new { refundRequestNo, expectedId = id },
            retry = new { refundRequestNo, clientSn, revision = (await Read(clientSn)).Revision, amount = 7m }
        };
        async Task Check(string status, decimal reserved, decimal refunded)
        {
            var (response, _) = await client.PostGqlRequest(operation, variables);
            var result = response["data"]!;
            var sync = result["syncPaymentRefund"]!;
            sync["id"]!.GetValue<string>().ShouldBe(id);
            sync["status"]!.GetValue<string>().ShouldBe(status);
            JsonNode.DeepEquals(sync, result["createPaymentRefund"]).ShouldBeTrue();
            var payment = await Read(clientSn);
            await TestExtensions.WriteBusinessEvidence(nameof(GraphQlRefundSyncAndReplayReturnTheSameAttemptBeforeAndAfterReceipt), new
            {
                role = "SuperAdmin", operation, variables, response, expected = new { status, reserved, refunded },
                payment.ReservedRefundAmount, payment.RefundedAmount
            });
            payment.ReservedRefundAmount.ShouldBe(reserved);
            payment.RefundedAmount.ShouldBe(refunded);
        }

        await Check("Processing", 7m, 0m);
        using var receipt = await callback.PostAsJsonAsync("/payments/notify/shouqianba/refund", new
        {
            clientSn, refundRequestNo, status = "Succeeded", refundTradeNo = "confirmed"
        });
        receipt.EnsureSuccessStatusCode();
        await Check("Succeeded", 0m, 7m);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallbackSettlesTheCheckedRecordsWithoutLoadingThemAgain(bool refund)
    {
        var (sn, number) = refund ? await Reserve() : ((await Start(Charge(), new Channel())).Payment.ClientSn, null);
        using var scope = ObserveQueries(out var queries);
        var attempts = new PaymentAttempts(scope.Resolve<IUnitOfWork>());
        var accepted = refund
            ? await attempts.ReceiveRefund(new CompletePaymentRefundRequest(number!, "tx", ClientSn: sn), PaymentProviderEnum.Virtual, default)
            : await attempts.ReceivePayment(new CompletePaymentRequest(sn, "tx"), PaymentProviderEnum.Virtual, default);

        Assert.True(accepted);
        var saved = await Read(sn);
        saved.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        saved.RefundedAmount.ShouldBe(refund ? 7m : 0m);
        Assert.Single(queries, q => q.Entity == typeof(Payment));
        Assert.Equal(refund ? 1 : 0, queries.Count(q => q.Entity == typeof(PaymentRefund)));
    }

    [Fact]
    public async Task SimultaneousVirtualReceiptsAreAcknowledgedAndSettleOnce()
    {
        using var client = AnonymousClient;
        var clientSn = (await Start(Charge(), new Channel())).Payment.ClientSn;
        var replies = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => client.PostAsJsonAsync("/payments/notify/shouqianba", new { clientSn, transactionId = "receipt" })));
        replies.All(x => x.IsSuccessStatusCode).ShouldBeTrue();
        (await Read(clientSn)).Status.ShouldBe(PaymentStatusEnum.Succeeded);
        var (payment, refund) = await Reserve();
        var results = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => client.PostAsJsonAsync("/payments/notify/shouqianba/refund", new
            {
                clientSn = payment, refundRequestNo = refund, status = "Succeeded", refundTradeNo = "tx"
            })));
        results.All(x => x.IsSuccessStatusCode).ShouldBeTrue();
        var saved = await Read(payment);
        saved.RefundedAmount.ShouldBe(7m);
        saved.ReservedRefundAmount.ShouldBe(0m);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefundReceiptRechecksTheOutcomeOfAnInFlightSettlement(bool commit)
    {
        var (clientSn, refundRequestNo) = await Reserve();
        using var first = ScopedService.CreateScope();
        var owner = first.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await owner.Request(new CompletePaymentRefundRequest(refundRequestNo, "first", ClientSn: clientSn));

        // 先行事务已经取得写入权. 模拟提交前有 360 毫秒的业务处理, 期间不能确认后到的回执.
        using var client = AnonymousClient;
        var notification = client.PostAsJsonAsync("/payments/notify/shouqianba/refund", new
        {
            clientSn, refundRequestNo, status = "Succeeded", refundTradeNo = "second"
        });
        var early = await Task.WhenAny(notification, Task.Delay(360)) == notification;
        if (commit) await owner.SaveChanges();
        else await owner.DbContext.AbortTransactionAsync();

        using var response = await notification;
        early.ShouldBeFalse();
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldBe("success");
        using var check = ScopedService.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var refund = (await reader.Request(new GetPaymentRefundRequest(refundRequestNo))).ShouldNotBeNull();
        refund.Status.ShouldBe(PaymentRefundStatusEnum.Succeeded);
        refund.RefundTradeNo.ShouldBe(commit ? "first" : "second");
        var payment = (await reader.Request(new GetPaymentRequest(clientSn))).ShouldNotBeNull();
        payment.RefundedAmount.ShouldBe(7m);
        payment.ReservedRefundAmount.ShouldBe(0m);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefundReceiptCanBeRedeliveredAfterCancellationOrUnresolvedContention(bool cancel)
    {
        var (clientSn, refundRequestNo) = await Reserve();
        using var first = ScopedService.CreateScope();
        var owner = first.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await owner.Request(new CompletePaymentRefundRequest(refundRequestNo, "uncommitted", ClientSn: clientSn));

        // 直接等待渠道处理结束, 避免把 HTTP 客户端断开误判为服务端已取消.
        var payload = new { clientSn, refundRequestNo, status = "Succeeded", refundTradeNo = "receipt" };
        using (var callback = ScopedService.CreateScope())
        {
            var provider = callback.ServiceProvider.GetServices<IPaymentProvider>().Single(x => x.Provider == PaymentProviderEnum.Virtual);
            var request = new DefaultHttpContext().Request;
            using var content = JsonContent.Create(payload);
            request.Body = await content.ReadAsStreamAsync();
            using var stop = new CancellationTokenSource(cancel ? TimeSpan.FromMilliseconds(250) : TimeSpan.FromSeconds(10));
            var error = await Record.ExceptionAsync(() => provider.HandleRefundNotifyAsync(request, stop.Token));
            if (cancel) error.ShouldBeAssignableTo<OperationCanceledException>();
            else (error is MongoCommandException { Code: 112 } or MongoWriteException { WriteError.Code: 112 }).ShouldBeTrue();
        }

        await owner.DbContext.AbortTransactionAsync();
        var pending = await Read(clientSn);
        pending.RefundedAmount.ShouldBe(0m);
        pending.ReservedRefundAmount.ShouldBe(7m);

        using var client = AnonymousClient;
        using var response = await client.PostAsJsonAsync("/payments/notify/shouqianba/refund", payload);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var settled = await Read(clientSn);
        settled.RefundedAmount.ShouldBe(7m);
        settled.ReservedRefundAmount.ShouldBe(0m);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task StaleRefundCannotSettleUsingANewerPayment(bool sync, bool succeeded)
    {
        var (clientSn, requestNo) = await Reserve();
        using var scope = ScopedService.CreateScope();
        var handler = WithChannel(scope, new Channel { RefundState = PaymentRefundStatusEnum.Succeeded });
        var lookup = new GetPaymentRefundRequest(requestNo);
        var stale = (PaymentRefund)(await handler.Uow.Request(lookup))!;
        stale.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        var expected = succeeded ? PaymentRefundStatusEnum.Succeeded : PaymentRefundStatusEnum.Failed;
        using (var winner = ScopedService.CreateScope())
        {
            var work = winner.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await work.Request(new CompletePaymentRefundRequest(requestNo, "winner", expected, clientSn));
            await work.SaveChanges();
        }

        // 失败后另一个退款可以占用原额度, 迟到回执不能借用这笔占额.
        if (!succeeded)
            await Refund(new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = NextNo(), Amount = 7m }, new Channel());

        var before = (Payment)(await Read(clientSn));
        var error = await Record.ExceptionAsync(() => sync
            ? handler.Handle(new SyncPaymentRefundRequest(requestNo), default)
            : handler.Handle(new CompletePaymentRefundRequest(requestNo, "late", ClientSn: clientSn), default));
        handler.Uow.DbContext.DomainEvents.OfType<PaymentRefundSucceededEvent>().ShouldBeEmpty();
        handler.Uow.DbContext.DomainEvents.OfType<PaymentRefundFailedEvent>().ShouldBeEmpty();
        var conflict = error.ShouldBeOfType<RevisionConflictException>();
        conflict.EntityType.ShouldBe(typeof(PaymentRefund));
        conflict.EntityId.ShouldBe(stale.Id);
        conflict.ExpectedRevision.ShouldBe(stale.Revision);
        stale.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        await handler.Uow.DbContext.AbortTransactionAsync();

        using var retry = ScopedService.CreateScope();
        var next = retry.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var actual = await next.Request(new CompletePaymentRefundRequest(requestNo, "late", ClientSn: clientSn));
        actual.Status.ShouldBe(expected);
        actual.RefundTradeNo.ShouldBe("winner");
        await next.SaveChanges();
        var saved = (Payment)(await Read(clientSn));
        saved.Revision.ShouldBe(before.Revision);
        saved.ModifiedOn.ShouldBe(before.ModifiedOn);
        saved.RefundedAmount.ShouldBe(succeeded ? 7m : 0m);
        saved.ReservedRefundAmount.ShouldBe(succeeded ? 0m : 7m);
    }

    [Fact]
    public async Task StalePaymentCannotReleaseANewerReservation()
    {
        var (clientSn, requestNo) = await Reserve();
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var stale = (Payment)(await work.Request(new GetPaymentRequest(clientSn)))!;
        await Refund(new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = NextNo(), Amount = 2m }, new Channel());

        var conflict = await Should.ThrowAsync<RevisionConflictException>(() =>
            work.Request(new CompletePaymentRefundRequest(requestNo, "late", PaymentRefundStatusEnum.Failed, clientSn)));
        conflict.EntityType.ShouldBe(typeof(Payment));
        conflict.EntityId.ShouldBe(stale.Id);
        work.DbContext.DomainEvents.OfType<PaymentRefundFailedEvent>().ShouldBeEmpty();
        await work.DbContext.AbortTransactionAsync();

        using var check = ScopedService.CreateScope();
        var refund = await check.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRefundRequest(requestNo));
        refund!.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        (await Read(clientSn)).ReservedRefundAmount.ShouldBe(9m);
    }

    [Fact]
    public async Task InconsistentRefundReservationStillFailsWithoutSettling()
    {
        var (clientSn, requestNo) = await Reserve();
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await work.DbContext.Collection<Payment>().UpdateOneAsync(x => x.ClientSn == clientSn,
            Builders<Payment>.Update.Set(x => x.ReservedRefundAmount, 0m));
        var error = await Should.ThrowAsync<BusinessException>(() =>
            work.Request(new CompletePaymentRefundRequest(requestNo, "receipt", ClientSn: clientSn)));
        error.Message.ShouldContain("退款占额不足");
        work.DbContext.DomainEvents.OfType<PaymentRefundSucceededEvent>().ShouldBeEmpty();
        await work.DbContext.AbortTransactionAsync();

        using var check = ScopedService.CreateScope();
        var refund = await check.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRefundRequest(requestNo));
        refund!.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        refund.FinishedAt.ShouldBeNull();
        (await Read(clientSn)).RefundedAmount.ShouldBe(0m);
    }

    [Fact]
    public async Task GraphQlRequiresAttemptNumbersAndReplaysPersistedPrepay()
    {
        using var client = SuperAdminClient;
        const string create = """
            mutation Create($request: CreatePaymentRequest!) {
              createPayment(request: $request) {
                payment { requestNo clientSn codeUrl reservedRefundAmount remainingRefundableAmount }
                prepay { outTradeNo codeUrl }
              }
            }
            """;
        var (missing, _) = await client.PostGqlRequest(create, new { request = new { subject = "test", amount = 8m } }, ignoreError: true);
        missing["errors"].ShouldNotBeNull();
        var requestNo = NextNo();
        var variables = new { request = new { requestNo, subject = "test", amount = 8m } };
        var (response, _) = await client.PostGqlRequest(create, variables);
        var (retry, _) = await client.PostGqlRequest(create, variables);
        var result = response["data"]!["createPayment"]!;
        JsonNode.DeepEquals(result, retry["data"]!["createPayment"]).ShouldBeTrue();
        var payment = result["payment"]!;
        payment["requestNo"]!.GetValue<string>().ShouldBe(requestNo);
        payment["remainingRefundableAmount"]!.GetValue<decimal>().ShouldBe(0m);
        payment["codeUrl"]!.GetValue<string>().ShouldBe(result["prepay"]!["codeUrl"]!.GetValue<string>());
        var clientSn = payment["clientSn"]!.GetValue<string>();
        var (lookup, _) = await client.PostGqlRequest("""
            query ByRequest($no: String!) {
              payments(filter: { requestNo: { eq: $no } }) { items { clientSn } }
            }
            """, new { no = requestNo });
        lookup["data"]!["payments"]!["items"]![0]!["clientSn"]!.GetValue<string>().ShouldBe(clientSn);
        var (refund, _) = await client.PostGqlRequest("""
            mutation Refund($request: CreatePaymentRefundRequest!) {
              createPaymentRefund(request: $request) { refundRequestNo }
            }
            """, new { request = new { clientSn, amount = 1m } }, ignoreError: true);
        refund["errors"].ShouldNotBeNull();
    }

    [Fact]
    public async Task SuccessBeforePrepayDoesNotLoseOriginalReceiptOrReplayCredentials()
    {
        var request = Charge();
        var channel = new Channel
        {
            BeforePrepay = async clientSn =>
            {
                using var scope = ScopedService.CreateScope();
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await work.Request(new CompletePaymentRequest(clientSn, "early-success"));
                await work.SaveChanges();
            },
        };
        var payment = (await Start(request, channel)).Payment;
        payment.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        payment.TransactionId.ShouldBe("early-success");
        var replay = await Start(request, channel);
        replay.Prepay.CodeUrl.ShouldBe($"mock://{payment.ClientSn}");
        replay.Prepay.PrepayId.ShouldBe("prepay-id");
        channel.Charges.ShouldBe(1);
    }

    [Fact]
    public async Task TenantCallbackUrlsRouteIdenticalRefundNumbersIndependently()
    {
        using var scope = ScopedService.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<PaymentNotifyUrlResolver>();
        var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var paymentPath = new Uri(resolver.GetPaymentNotifyUrl()).PathAndQuery;
        var refundPath = new Uri(resolver.GetRefundNotifyUrl()).PathAndQuery;
        paymentPath.ShouldBe("/payments/notify/shouqianba");
        refundPath.ShouldBe("/payments/notify/shouqianba/refund");
        var refundRequestNo = NextNo();
        using var client = AnonymousClient;
        async Task<(string ClientSn, string Url, string Code)> Prepare(string code)
        {
            using var _ = tenant.Change(code);
            var paymentUrl = new Uri(resolver.GetPaymentNotifyUrl());
            var refundUrl = new Uri(resolver.GetRefundNotifyUrl());
            QueryHelpers.ParseQuery(paymentUrl.Query)["__tenant"].ToString().ShouldBe(code);
            QueryHelpers.ParseQuery(refundUrl.Query)["__tenant"].ToString().ShouldBe(code);
            var clientSn = (await Start(Charge(), new Channel(), code)).Payment.ClientSn;
            using var receipt = await client.PostAsJsonAsync(paymentUrl.PathAndQuery, new { clientSn, transactionId = "paid" });
            receipt.StatusCode.ShouldBe(HttpStatusCode.OK);
            await Refund(new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn, code)).Revision, Amount = 4m, RefundRequestNo = refundRequestNo }, new Channel(), code);
            return (clientSn, refundUrl.PathAndQuery, code);
        }
        var one = await Prepare($"a +&{NextNo()}");
        var two = await Prepare($"b-{NextNo()}");
        using var success = await client.PostAsJsonAsync(one.Url, new { refundRequestNo, status = "Succeeded" });
        success.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Read(one.ClientSn, one.Code)).RefundedAmount.ShouldBe(4m);
        (await Read(two.ClientSn, two.Code)).ReservedRefundAmount.ShouldBe(4m);
        using var failed = await client.PostAsJsonAsync(two.Url, new { refundRequestNo, status = "Failed" });
        failed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Read(two.ClientSn, two.Code)).RemainingRefundableAmount.ShouldBe(10m);
        (await Read(one.ClientSn, one.Code)).RemainingRefundableAmount.ShouldBe(6m);
        resolver.GetRefundNotifyUrl().ShouldNotContain("__tenant");
    }

    private static string NextNo() => Guid.NewGuid().ToString("N")[..20];

    private async Task<CreatePaymentResult> Start(CreatePaymentRequest request, Channel channel, string? tenant = null)
    {
        using var scope = ScopedService.CreateScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var handler = WithChannel(scope, channel);
        var result = await handler.Handle(request, default);
        await handler.Uow.SaveChanges();
        return result;
    }

    private async Task<IPaymentRefund> Refund(CreatePaymentRefundRequest request, Channel channel, string? tenant = null)
    {
        using var scope = ScopedService.CreateScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var handler = WithChannel(scope, channel);
        var result = await handler.Handle(request, default);
        await handler.Uow.SaveChanges();
        return result;
    }

    private async Task<string> Paid(string? tenant = null, CreatePaymentRequest? request = null)
    {
        using var scope = ScopedService.CreateScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = (await work.Request(request ?? Charge())).Payment;
        await work.Request(new CompletePaymentRequest(payment.ClientSn, "tx"));
        await work.SaveChanges();
        return payment.ClientSn;
    }

    private async Task<IPayment> Read(string clientSn, string? tenant = null)
    {
        using var scope = ScopedService.CreateScope();
        using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var payment = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRequest(clientSn));
        return payment.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("$")]
    public async Task AttemptNoReplaysOriginalPrepayAndAllowsAnotherAttemptForOrder(string prefix)
    {
        var channel = new Channel();
        var request = Charge() with { RequestNo = prefix + NextNo(), AuthCode = "test" };
        var first = await Start(request, channel);
        var again = await Start(request, channel);
        again.Payment.ClientSn.ShouldBe(first.Payment.ClientSn);
        again.Prepay.TradeNo.ShouldBe("prepay-trade");
        again.Prepay.PrepayId.ShouldBe("prepay-id");
        again.Prepay.CodeUrl.ShouldBe(first.Prepay.CodeUrl);
        await Should.ThrowAsync<BusinessException>(() => Start(request with { AuthCode = "different" }, channel));
        await Should.ThrowAsync<BusinessException>(() => Start(request with { Amount = 11m }, channel));
        await Should.ThrowAsync<BusinessException>(() => Start(request with { BusinessOrderId = NextNo() }, channel));
        var next = await Start(request with { RequestNo = NextNo() }, channel);
        next.Payment.ClientSn.ShouldNotBe(first.Payment.ClientSn);
        channel.Charges.ShouldBe(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HostPaymentReplayPreservesLegacyRegistration(bool missing)
    {
        var request = Charge();
        var tenant = NextNo();
        var channel = new Channel();
        var host = await Start(request, channel);
        var other = await Start(request, channel, tenant);
        using var scope = ScopedService.CreateScope();
        var collection = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<Payment>();
        await collection.UpdateOneAsync(x => x.Id == host.Payment.Id, missing
            ? Builders<Payment>.Update.Unset(x => x.TenantCode)
            : Builders<Payment>.Update.Set(x => x.TenantCode, null!));

        var before = await collection.Find(x => x.Id == host.Payment.Id).SingleAsync();
        var replay = await Start(request, channel);
        var tenantReplay = await Start(request, channel, tenant);
        var after = await collection.Find(x => x.Id == host.Payment.Id).SingleAsync();
        after.Revision.ShouldBe(before.Revision, $"Stored owner changed from {before.TenantCode ?? "null"} to '{after.TenantCode}'");
        var count = await collection.CountDocumentsAsync(x => x.RequestNo == request.RequestNo);
        after.TenantCode.ShouldBe(before.TenantCode);
        replay.Payment.Id.ShouldBe(host.Payment.Id, $"registrations={count}, channelCalls={channel.Charges}");
        replay.Prepay.CodeUrl.ShouldBe(host.Prepay.CodeUrl);
        tenantReplay.Payment.Id.ShouldBe(other.Payment.Id);
        count.ShouldBe(2);
        channel.Charges.ShouldBe(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HostRefundUsesLegacyPayment(bool missing)
    {
        var clientSn = await Paid();
        using var scope = ScopedService.CreateScope();
        var collection = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<Payment>();
        await collection.UpdateOneAsync(x => x.ClientSn == clientSn, missing
            ? Builders<Payment>.Update.Unset(x => x.TenantCode)
            : Builders<Payment>.Update.Set(x => x.TenantCode, null!));
        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = NextNo(), Amount = 3m };
        var channel = new Channel();
        await Should.ThrowAsync<BusinessException>(() => Refund(request, channel, NextNo()));
        var first = await Refund(request, channel);
        (await Refund(request, channel)).Id.ShouldBe(first.Id);
        channel.Refunds.ShouldBe(1);
        (await Read(clientSn)).ReservedRefundAmount.ShouldBe(3m);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HostRefundLookupAndReplayPreserveLegacyRegistration(bool missing)
    {
        var tenant = NextNo();
        var hostSn = await Paid();
        var otherSn = await Paid(tenant);
        var request = new CreatePaymentRefundRequest { ClientSn = hostSn, Revision = (await Read(hostSn)).Revision, RefundRequestNo = NextNo(), Amount = 3m };
        var channel = new Channel();
        var host = await Refund(request, channel);
        var other = await Refund(request with { ClientSn = otherSn, Revision = (await Read(otherSn, tenant)).Revision }, channel, tenant);
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var collection = work.DbContext.Collection<PaymentRefund>();
        await collection.UpdateOneAsync(x => x.Id == host.Id, missing
            ? Builders<PaymentRefund>.Update.Unset(x => x.TenantCode)
            : Builders<PaymentRefund>.Update.Set(x => x.TenantCode, null!));

        using var admin = SuperAdminClient;
        var (rows, _) = await admin.PostGqlRequest("""
            query Scope($no: String!, $sn: String!) {
              paymentRefunds(filter: { refundRequestNo: { eq: $no } }) { totalCount items { id clientSn } }
              paymentRefund(refundRequestNo: $no) { id }
              payments(filter: { clientSn: { eq: $sn } }) { totalCount }
              payment(clientSn: $sn) { id }
            }
            """, new { no = request.RefundRequestNo, sn = otherSn });
        var result = rows["data"]!;
        result["paymentRefunds"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
        result["paymentRefunds"]!["items"]![0]!["id"]!.GetValue<string>().ShouldBe(host.Id);
        result["paymentRefund"]!["id"]!.GetValue<string>().ShouldBe(host.Id);
        result["payments"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
        result["payment"].ShouldBeNull();
        var (stale, _) = await admin.PostGqlRequest("""
            mutation Sync($request: SyncPaymentRefundRequest!) {
              syncPaymentRefund(request: $request) { id }
            }
            """, new { request = new { refundRequestNo = request.RefundRequestNo, expectedId = other.Id } }, ignoreError: true);
        stale["errors"]![0]!["extensions"]!["code"]!.GetValue<string>().ShouldBe("VALIDATION_ERROR");

        var lookup = new GetPaymentRefundRequest(request.RefundRequestNo);
        var before = await collection.Find(x => x.Id == host.Id).SingleAsync();
        var saved = await work.Request(lookup);
        var replay = await Refund(request, channel);
        var after = await collection.Find(x => x.Id == host.Id).SingleAsync();
        after.Revision.ShouldBe(before.Revision, $"Stored owner changed from {before.TenantCode ?? "null"} to '{after.TenantCode}'");
        var count = await collection.CountDocumentsAsync(x => x.RefundRequestNo == request.RefundRequestNo);
        var balance = (await Read(hostSn)).ReservedRefundAmount;
        after.TenantCode.ShouldBe(before.TenantCode);
        saved.ShouldNotBeNull($"registrations={count}, channelCalls={channel.Refunds}, reserved={balance}");
        saved.Id.ShouldBe(host.Id);
        replay.Id.ShouldBe(host.Id);
        count.ShouldBe(2);
        channel.Refunds.ShouldBe(2);
        balance.ShouldBe(3m);

        await work.Request(new CompletePaymentRefundRequest(request.RefundRequestNo, "host", PaymentRefundStatusEnum.Succeeded, hostSn));
        await work.SaveChanges();
        var (synced, _) = await admin.PostGqlRequest("""
            mutation Sync($request: SyncPaymentRefundRequest!) {
              syncPaymentRefund(request: $request) { id }
            }
            """, new { request = new { refundRequestNo = request.RefundRequestNo, expectedId = host.Id } });
        synced["data"]!["syncPaymentRefund"]!["id"]!.GetValue<string>().ShouldBe(host.Id);
        (await Read(hostSn)).RefundedAmount.ShouldBe(3m);
        using var check = ScopedService.CreateScope();
        using var _ = check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var isolated = await check.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(lookup);
        isolated!.Id.ShouldBe(other.Id);
        isolated.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
    }

    [Fact]
    public async Task AmbiguousHostPaymentRequestDoesNotChargeAgain()
    {
        var request = Charge();
        var channel = new Channel();
        await Start(request, channel);
        var legacy = await Start(request with { RequestNo = NextNo() }, channel);
        using var scope = ScopedService.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<Payment>();
        await payments.UpdateOneAsync(x => x.Id == legacy.Payment.Id, Builders<Payment>.Update
            .Set(x => x.TenantCode, null!).Set(x => x.RequestNo, request.RequestNo));
        var error = await Record.ExceptionAsync(() => Start(request, channel));
        channel.Charges.ShouldBe(2);
        (await payments.CountDocumentsAsync(x => x.RequestNo == request.RequestNo)).ShouldBe(2);
        error.ShouldBeOfType<BusinessException>().Message.ShouldContain("支付请求号重复");
    }

    [Fact]
    public async Task AmbiguousHostRefundRequestCannotBeReadOrSubmittedAgain()
    {
        var first = await Paid();
        var second = await Paid();
        var channel = new Channel();
        var request = new CreatePaymentRefundRequest { ClientSn = first, Revision = (await Read(first)).Revision, RefundRequestNo = NextNo(), Amount = 3m };
        await Refund(request, channel);
        var legacy = await Refund(request with { ClientSn = second, Revision = (await Read(second)).Revision, RefundRequestNo = NextNo() }, channel);
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var refunds = work.DbContext.Collection<PaymentRefund>();
        await refunds.UpdateOneAsync(x => x.Id == legacy.Id, Builders<PaymentRefund>.Update
            .Set(x => x.TenantCode, null!).Set(x => x.RefundRequestNo, request.RefundRequestNo));
        var lookup = await Record.ExceptionAsync(() => work.Request(new GetPaymentRefundRequest(request.RefundRequestNo)));
        var replay = await Record.ExceptionAsync(() => Refund(request, channel));
        channel.Refunds.ShouldBe(2);
        (await refunds.CountDocumentsAsync(x => x.RefundRequestNo == request.RefundRequestNo)).ShouldBe(2);
        (await Read(first)).ReservedRefundAmount.ShouldBe(3m);
        (await Read(second)).ReservedRefundAmount.ShouldBe(3m);
        lookup.ShouldBeOfType<BusinessException>().Message.ShouldContain("退款请求号重复");
        replay.ShouldBeOfType<BusinessException>().Message.ShouldContain("退款请求号重复");
    }

    [Fact]
    public async Task ChargeAndRefundRequestNosAreTenantScoped()
    {
        var request = Charge();
        var firstTenant = NextNo();
        var secondTenant = NextNo();
        var first = await Paid(firstTenant, request);
        var second = await Paid(secondTenant, request);
        first.ShouldNotBe(second);
        var channel = new Channel();
        var refund = new CreatePaymentRefundRequest { ClientSn = first, Revision = (await Read(first, firstTenant)).Revision, RefundRequestNo = NextNo(), Amount = 3m };
        await Refund(refund, channel, firstTenant);
        await Should.ThrowAsync<BusinessException>(() => Refund(refund, channel, secondTenant));
        await Refund(refund with { ClientSn = second, Revision = (await Read(second, secondTenant)).Revision }, channel, secondTenant);
        channel.Refunds.ShouldBe(2);
    }

    [Fact]
    public async Task PaymentReplayDoesNotRequireTheOriginalProviderToRemainRegistered()
    {
        var request = Charge() with { Provider = PaymentProviderEnum.Virtual };
        var original = await Start(request, new Channel());
        using var scope = ScopedService.CreateScope();
        var handler = ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider, (IEnumerable<IPaymentProvider>)Array.Empty<IPaymentProvider>());
        var replay = await handler.Handle(request, default);
        replay.Payment.Id.ShouldBe(original.Payment.Id);
        replay.Prepay.CodeUrl.ShouldBe(original.Prepay.CodeUrl);
        replay.Prepay.TradeNo.ShouldBe(original.Prepay.TradeNo);
    }

    [Fact]
    public async Task MissingRefundProviderDoesNotConsumeTheRequestOrReserveFunds()
    {
        var clientSn = await Paid();
        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = NextNo(), Amount = 7m };
        using var scope = ScopedService.CreateScope();
        var handler = ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider, (IEnumerable<IPaymentProvider>)Array.Empty<IPaymentProvider>());
        var error = await Should.ThrowAsync<BusinessException>(() => handler.Handle(request, default));
        error.Message.ShouldContain("not registered");
        (await Read(clientSn)).RemainingRefundableAmount.ShouldBe(10m);

        var channel = new Channel();
        await Refund(request, channel);
        channel.Refunds.ShouldBe(1);
        (await Read(clientSn)).ReservedRefundAmount.ShouldBe(7m);
    }

    [Fact]
    public async Task ParallelSameNumberCallsOnlyReachChannelOnce()
    {
        var channel = new Channel();
        var request = Charge();
        var payments = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => Start(request, channel))));
        channel.Charges.ShouldBe(1);
        payments.Select(x => x.Payment.ClientSn).Distinct().Count().ShouldBe(1);
        var clientSn = payments[0].Payment.ClientSn;
        (await Start(request, channel)).Prepay.CodeUrl.ShouldBe($"mock://{clientSn}");

        using (var scope = ScopedService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await work.Request(new CompletePaymentRequest(clientSn, "tx"));
            await work.SaveChanges();
        }
        var refund = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, Amount = 6m, RefundRequestNo = NextNo() };
        var refunds = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => Refund(refund, channel))));
        refunds.Select(x => x.Id).Distinct().Count().ShouldBe(1);
        await Should.ThrowAsync<BusinessException>(() => Refund(refund with { Amount = 1m }, channel));
        channel.Refunds.ShouldBe(1);
        (await Read(clientSn)).ReservedRefundAmount.ShouldBe(6m);
    }

    [Fact]
    public async Task IndependentRefundNumberCannotBeReusedForABusinessApplication()
    {
        var (clientSn, number) = await Reserve();
        var payment = await Read(clientSn);
        var request = new CreatePaymentRefundRequest
        {
            ClientSn = clientSn, RefundRequestNo = number, Amount = 7m, Revision = payment.Revision
        };
        using (var scope = ScopedService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var error = await Should.ThrowAsync<BusinessException>(() =>
                work.Request(request with { BusinessRequestId = NextNo() }));
            error.ExceptionCode.ShouldBe(GeexExceptionType.ValidationFailed.Value);
        }

        using var check = ScopedService.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var original = reader.Query<PaymentRefund>().Single(x => x.RefundRequestNo == number);
        (await reader.Request(request)).Id.ShouldBe(original.Id);
        var saved = await Read(clientSn);
        saved.Revision.ShouldBe(payment.Revision);
        saved.ReservedRefundAmount.ShouldBe(7m);
    }

    [Fact]
    public async Task ReviewedRefundRejectsAnEarlierBalanceAcrossRequestsButReplaysTheAcceptedNumber()
    {
        var clientSn = await Paid(request: Charge() with { Amount = 8m });
        var channel = new Channel();
        var request = new CreatePaymentRefundRequest
        {
            ClientSn = clientSn, Amount = 2m, RefundRequestNo = NextNo(), Revision = (await Read(clientSn)).Revision
        };
        var first = await Refund(request, channel);
        var second = request with { RefundRequestNo = NextNo() };
        var conflict = await Should.ThrowAsync<BusinessException>(() => Refund(second, channel));
        conflict.ExceptionCode.ShouldBe(GeexExceptionType.Conflict.Value);
        using var client = SuperAdminClient;
        var (summary, _) = await client.PostGqlRequest("""
            query($sn: String!) {
                payment(clientSn: $sn) { revision remainingRefundableAmount reservedRefundAmount }
                paymentRefunds(filter: { clientSn: { eq: $sn } }, take: 10) {
                    totalCount items { id amount }
                }
            }
            """, new { sn = clientSn });
        var data = summary["data"]!;
        var latest = data["payment"]!;
        latest["reservedRefundAmount"]!.GetValue<decimal>().ShouldBe(2m);
        latest["remainingRefundableAmount"]!.GetValue<decimal>().ShouldBe(6m);
        data["paymentRefunds"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
        var only = data["paymentRefunds"]!["items"]!.AsArray().Single()!;
        only["id"]!.GetValue<string>().ShouldBe(first.Id);
        only["amount"]!.GetValue<decimal>().ShouldBe(2m);
        channel.Refunds.ShouldBe(1);
        var confirmed = second with { Revision = latest["revision"]!.GetValue<string>() };
        var retried = await Refund(confirmed, channel);
        retried.Id.ShouldNotBe(first.Id);
        (await Refund(confirmed, channel)).Id.ShouldBe(retried.Id);
        (await Read(clientSn)).ReservedRefundAmount.ShouldBe(4m);
        channel.Refunds.ShouldBe(2);
    }

    [Fact]
    public async Task ConcurrentRefundMustBeReviewedEvenWhenBothAmountsWouldFit()
    {
        var clientSn = await Paid();
        var winner = new Channel();
        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = NextNo(), Amount = 2m };
        var competing = request with { RefundRequestNo = NextNo() };
        var second = new Channel { BeforeReserve = () => Refund(competing, winner) };

        var conflict = await Should.ThrowAsync<BusinessException>(() => Refund(request, second));
        conflict.ExceptionCode.ShouldBe(GeexExceptionType.Conflict.Value);
        winner.Refunds.ShouldBe(1);
        second.Refunds.ShouldBe(0);
        (await Read(clientSn)).RemainingRefundableAmount.ShouldBe(8m);
        await Refund(request with { Revision = (await Read(clientSn)).Revision }, winner);
        winner.Refunds.ShouldBe(2);
        (await Read(clientSn)).RemainingRefundableAmount.ShouldBe(6m);
    }

    [Fact]
    public async Task RefundAgainstAnAlreadyReducedBalanceReturnsConflictBeforeTheProvider()
    {
        var clientSn = await Paid();
        var channel = new Channel();
        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = NextNo(), Amount = 7m };
        await Refund(request, channel);
        var conflict = await Should.ThrowAsync<BusinessException>(() => Refund(request with { RefundRequestNo = NextNo() }, channel));
        conflict.ExceptionCode.ShouldBe(GeexExceptionType.Conflict.Value);
        channel.Refunds.ShouldBe(1);
        (await Read(clientSn)).RemainingRefundableAmount.ShouldBe(3m);
    }

    [Fact]
    public async Task CompetingRefundsCannotExceedAvailableBalance()
    {
        var clientSn = await Paid();
        var channel = new Channel();
        async Task<bool> TryReserve()
        {
            try
            {
                await Refund(new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, Amount = 7m, RefundRequestNo = NextNo() }, channel);
                return true;
            }
            catch (BusinessException ex)
            {
                ex.ExceptionCode.ShouldBe(GeexExceptionType.Conflict.Value);
                ex.Message.ShouldContain("剩余可退金额");
                return false;
            }
        }
        var attempts = await Task.WhenAll(Task.Run(TryReserve), Task.Run(TryReserve));
        attempts.Count(x => x).ShouldBe(1);
        channel.Refunds.ShouldBe(1);
        var payment = await Read(clientSn);
        payment.RemainingRefundableAmount.ShouldBe(3m);
        payment.RefundedAmount.ShouldBe(0m);
        await TestExtensions.WriteBusinessEvidence(nameof(CompetingRefundsCannotExceedAvailableBalance), new
        {
            clientSn, channel.Refunds, payment.RefundedAmount, payment.ReservedRefundAmount, payment.RemainingRefundableAmount
        });
    }

    [Fact]
    public async Task UnknownOutcomePreservesAttemptAndReservationWithoutResending()
    {
        var channel = new Channel { Timeout = true };
        var charge = Charge();
        await Should.ThrowAsync<TimeoutException>(() => Start(charge, channel));
        (await Start(charge, channel)).Payment.Status.ShouldBe(PaymentStatusEnum.Pending);
        channel.Charges.ShouldBe(1);

        var clientSn = await Paid();
        var refund = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, Amount = 6m, RefundRequestNo = NextNo() };
        await Should.ThrowAsync<TimeoutException>(() => Refund(refund, channel));
        (await Refund(refund, channel)).Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        (await Read(clientSn)).RemainingRefundableAmount.ShouldBe(4m);
        channel.Refunds.ShouldBe(1);
    }

    [Fact]
    public async Task FailedAttemptIsReplayableAndNewRequestMayUseReleasedAmount()
    {
        var clientSn = await Paid();
        var channel = new Channel { InitialRefundState = PaymentRefundStatusEnum.Failed };
        var refund = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, Amount = 10m, RefundRequestNo = NextNo() };
        (await Refund(refund, channel)).Status.ShouldBe(PaymentRefundStatusEnum.Failed);
        (await Refund(refund, channel)).Status.ShouldBe(PaymentRefundStatusEnum.Failed);
        channel.Refunds.ShouldBe(1);
        (await Read(clientSn)).RemainingRefundableAmount.ShouldBe(10m);
        await Refund(refund with { RefundRequestNo = NextNo(), Revision = (await Read(clientSn)).Revision }, new Channel { InitialRefundState = PaymentRefundStatusEnum.Succeeded });
        var payment = await Read(clientSn);
        payment.RefundedAmount.ShouldBe(10m);
        payment.ReservedRefundAmount.ShouldBe(0m);
    }

    [Fact]
    public async Task RepeatedRefundNotificationsSettleOnceAndIgnoreStaleFailure()
    {
        var (clientSn, refundRequestNo) = await Reserve();
        using var client = AnonymousClient;
        foreach (var status in new[] { "Processing", "Succeeded", "Succeeded", "Failed" })
        {
            using var response = await client.PostAsJsonAsync("/payments/notify/shouqianba/refund", new
            {
                clientSn, refundRequestNo, status, refundTradeNo = $"trade-{status}"
            });
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        var payment = await Read(clientSn);
        payment.ReservedRefundAmount.ShouldBe(0m);
        payment.RefundedAmount.ShouldBe(7m);
        payment.RemainingRefundableAmount.ShouldBe(3m);
    }

    private async Task<IPayment> CreatePendingReview(string? transactionId)
    {
        using var setup = ScopedService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Virtual }, NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkClosed();
        await work.SaveChanges();
        await work.Request(new CompletePaymentRequest(payment.ClientSn, transactionId));
        await work.SaveChanges();
        var reviewed = await Read(payment.ClientSn);
        reviewed.Status.ShouldBe(PaymentStatusEnum.ReviewRequired);
        return reviewed;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaymentReviewRejectsStaleConfirmationBeforeQueryingChannel(bool preloaded)
    {
        var reviewed = await CreatePendingReview(null);
        using var scope = ScopedService.CreateScope();
        var channel = new Channel { Receipt = new() { Status = PaymentStatusEnum.Succeeded, TransactionId = "late" } };
        var handler = WithChannel(scope, channel);
        if (preloaded)
            (await handler.Uow.Request(new GetPaymentRequest(reviewed.ClientSn)))!.Revision.ShouldBe(reviewed.Revision);

        using var callback = ScopedService.CreateScope();
        var work = callback.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await work.Request(new CompletePaymentRequest(reviewed.ClientSn, "late"));
        await work.SaveChanges();
        var current = await Read(reviewed.ClientSn);
        current.Status.ShouldBe(PaymentStatusEnum.ReviewRequired);
        current.TransactionId.ShouldBe("late");
        current.Revision.ShouldNotBe(reviewed.Revision);

        var request = new ConfirmPaymentReviewRequest(reviewed.ClientSn, reviewed.Revision);
        var error = await Record.ExceptionAsync(() => handler.Handle(request, default));
        channel.Queries.ShouldBe(0);
        error.ShouldBeOfType<WriteConflictException>().Reason.ShouldBe(WriteConflictReason.RevisionChanged);
        handler.Uow.DbContext.DomainEvents.OfType<PaymentSucceededEvent>().ShouldBeEmpty();
        (await Read(reviewed.ClientSn)).Revision.ShouldBe(current.Revision);

        await handler.Handle(new ConfirmPaymentReviewRequest(current.ClientSn, current.Revision), default);
        await handler.Uow.SaveChanges();
        var confirmed = await Read(current.ClientSn);
        confirmed.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        (await handler.Handle(request, default)).Revision.ShouldBe(confirmed.Revision);
        channel.Queries.ShouldBe(1);
    }

    [Fact]
    public async Task PaymentReviewCannotConfirmAnUncommittedTransactionId()
    {
        var reviewed = await CreatePendingReview(null);
        using var scope = ScopedService.CreateScope();
        var channel = new Channel { Receipt = new() { Status = PaymentStatusEnum.Succeeded, TransactionId = "late" } };
        var handler = WithChannel(scope, channel);
        await handler.Uow.Request(new CompletePaymentRequest(reviewed.ClientSn, "late"));
        var request = new ConfirmPaymentReviewRequest(reviewed.ClientSn, reviewed.Revision);
        await Should.ThrowAsync<BusinessException>(() => handler.Handle(request, default));
        channel.Queries.ShouldBe(0);
        handler.Uow.DbContext.DomainEvents.OfType<PaymentSucceededEvent>().ShouldBeEmpty();
        (await Read(reviewed.ClientSn)).TransactionId.ShouldBeNull();
    }

    [Fact]
    public async Task PaymentReviewGraphQlRequiresOriginalRevision()
    {
        var payment = await CreatePendingReview("late");
        var clientSn = payment.ClientSn;
        using var admin = SuperAdminClient;
        const string query = "mutation($request: ConfirmPaymentReviewRequest!) { confirmPaymentReview(request: $request) { status } }";
        object[] incomplete = [new { clientSn }, new { clientSn, revision = (string?)null }];
        foreach (var request in incomplete)
        {
            var (result, _) = await admin.PostGqlRequest(query, new { request }, ignoreError: true);
            result["errors"].ShouldNotBeNull();
            result["data"]?["confirmPaymentReview"].ShouldBeNull();
        }

        var variables = new { request = new { clientSn, revision = "stale" } };
        using var response = await admin.PostAsJsonAsync("/graphql", new { query, variables });
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var (rejected, _) = await response.ParseGraphQLResponse(ignoreError: true);
        rejected["errors"]![0]!["extensions"]!["reason"]!.GetValue<string>().ShouldBe("RevisionChanged");
        var pending = await Read(clientSn);
        pending.Revision.ShouldBe(payment.Revision);
        pending.Status.ShouldBe(PaymentStatusEnum.ReviewRequired);
        pending.ReviewConfirmedAt.ShouldBeNull();
        pending.PaidAt.ShouldBeNull();
    }

    [Fact]
    public async Task LateNotificationRequiresPermissionAndFreshMatchingReceipt()
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = (await work.Request(Charge())).Payment;
        var clientSn = payment.ClientSn;
        await work.Request(new ClosePaymentRequest(clientSn, payment.Revision));
        var username = $"review_{NextNo()}";
        var user = work.Create(new CreateUserRequest
        {
            Username = username, Nickname = username, Password = "TestReview123!", IsEnable = true, RoleIds = [], Organizations = []
        });
        await work.SaveChanges();

        using var anonymous = AnonymousClient;
        using var receipt = await anonymous.PostAsJsonAsync("/payments/notify/shouqianba", new { clientSn, transactionId = "late" });
        receipt.StatusCode.ShouldBe(HttpStatusCode.OK);
        var reviewed = await Read(clientSn);
        using (var check = ScopedService.CreateScope())
        {
            var handler = WithChannel(check, new Channel
            {
                Receipt = new PaymentQueryResult { Status = PaymentStatusEnum.Succeeded, TransactionId = "another" }
            });
            await handler.Handle(new SyncPaymentRequest(clientSn), default);
            await Should.ThrowAsync<BusinessException>(() => handler.Handle(new ConfirmPaymentReviewRequest(clientSn, reviewed.Revision), default));
            handler.Uow.DbContext.DomainEvents.OfType<PaymentSucceededEvent>().ShouldBeEmpty();
            await handler.Uow.SaveChanges();
        }
        var pending = await Read(clientSn);
        pending.Status.ShouldBe(PaymentStatusEnum.ReviewRequired);
        pending.RemainingRefundableAmount.ShouldBe(0m);
        pending.ReviewReason.ShouldBe("Closed");
        pending.ReviewStartedAt.ShouldNotBeNull();
        pending.PaidAt.ShouldBeNull();

        const string mutation = """
            mutation($request: ConfirmPaymentReviewRequest!) {
              confirmPaymentReview(request: $request) {
                requestNo clientSn status reviewReason reviewStartedAt reviewConfirmedAt paidAt transactionId
              }
            }
            """;
        var variables = new { request = new { clientSn, revision = pending.Revision } };
        using var actor = UserClient(username);
        using var denied = await actor.PostAsJsonAsync("/graphql", new { query = mutation, variables });
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Read(clientSn)).Status.ShouldBe(PaymentStatusEnum.ReviewRequired);

        PaymentsPermission.ConfirmReview.Value.ShouldBe("Payments_mutation_confirmPaymentReview");
        await SaveUserPermissions(user.Id, PaymentsPermission.ConfirmReview);
        var (allowed, _) = await actor.PostGqlRequest(mutation, variables);
        allowed["data"]!["confirmPaymentReview"]!["status"]!.GetValue<string>().ShouldBe("Succeeded");
        var confirmed = await Read(clientSn);
        confirmed.RemainingRefundableAmount.ShouldBe(10m);
        confirmed.ReviewConfirmedAt.ShouldNotBeNull();
        confirmed.PaidAt.ShouldNotBeNull();
        confirmed.TransactionId.ShouldBe("late");
        await actor.PostGqlRequest(mutation, variables);
        var replayed = await Read(clientSn);
        replayed.PaidAt.ShouldBe(confirmed.PaidAt);
        replayed.Revision.ShouldBe(confirmed.Revision);
    }

    [Fact]
    public async Task PaymentProviderCanConfirmADeclineOnCreationAndReplayIt()
    {
        using var scope = ScopedService.CreateScope();
        var request = Charge();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Attach(new MockRule("decline", MockTargetEnum.PaymentProvider, "CreatePaymentAsync", MockOutcomeEnum.Return,
            match: new JsonObject { ["RequestNo"] = request.RequestNo },
            response: JsonNode.Parse("""{"confirmedStatus":"Failed"}""")));
        await work.SaveChanges();

        var mock = new MockPaymentProvider(new Channel(), work, new HttpContextAccessor());
        var result = await WithChannel(scope, mock).Handle(request, default);
        result.Payment.Status.ShouldBe(PaymentStatusEnum.Failed);
        var retry = new Channel();
        var replay = await Start(request, retry);
        replay.Payment.Id.ShouldBe(result.Payment.Id);
        replay.Payment.Status.ShouldBe(PaymentStatusEnum.Failed);
        retry.Charges.ShouldBe(0);
    }

    [Fact]
    public async Task MockRulesControlProcessingAndFailure()
    {
        var processing = new MockRule("hold", MockTargetEnum.PaymentProvider, "RefundAsync", MockOutcomeEnum.Return,
            response: JsonNode.Parse("""{"status":"Processing","refundTradeNo":"ref-1"}"""));
        var failed = new MockRule("fail", MockTargetEnum.PaymentProvider, "QueryRefundAsync", MockOutcomeEnum.Return,
            response: JsonNode.Parse("""{"status":"Failed"}"""));
        processing.DeserializeResponse<PaymentRefundResult>(JsonExtension.DefaultSerializeSettings).Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        failed.DeserializeResponse<PaymentRefundResult>(JsonExtension.DefaultSerializeSettings).Status.ShouldBe(PaymentRefundStatusEnum.Failed);

        var (clientSn, refund) = await Reserve();
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Attach(new MockRule("fail", MockTargetEnum.PaymentProvider, "QueryRefundAsync", MockOutcomeEnum.Return,
            match: new JsonObject { ["RefundRequestNo"] = refund }, response: failed.Response));
        await work.SaveChanges();
        var mock = new MockPaymentProvider(new Channel(), work, new HttpContextAccessor());
        var handler = WithChannel(scope, mock);
        var result = await handler.Handle(new SyncPaymentRefundRequest(refund), default);
        await work.SaveChanges();
        result.Status.ShouldBe(PaymentRefundStatusEnum.Failed);
        (await Read(clientSn)).RemainingRefundableAmount.ShouldBe(10m);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(false, "")]
    public async Task LegacyPaymentAndRefundCanSettleOnce(bool missing, string? revision)
    {
        var pending = (await Start(Charge(), new Channel())).Payment.ClientSn;
        var (paid, refund) = await Reserve();
        using (var scope = ScopedService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            UpdateDefinition<T> Legacy<T>() where T : IRevisioned => missing
                ? Builders<T>.Update.Unset(x => x.Revision)
                : Builders<T>.Update.Set(x => x.Revision, revision!);
            await work.DbContext.Collection<Payment>().UpdateManyAsync(x => x.ClientSn == pending || x.ClientSn == paid,
                Legacy<Payment>().Unset(x => x.RequestNo));
            await work.DbContext.Collection<PaymentRefund>().UpdateOneAsync(x => x.RefundRequestNo == refund, Legacy<PaymentRefund>());
            await new _639330080519938554_payment_attempts().UpgradeAsync(work);
        }

        string? settledRefundRevision = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var scope = ScopedService.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await work.Request(new CompletePaymentRequest(pending, "settled"));
            await work.Request(new CompletePaymentRefundRequest(refund, "refunded", ClientSn: paid));
            await work.SaveChanges();

            using var check = ScopedService.CreateScope();
            var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var stored = (await reader.Request(new GetPaymentRefundRequest(refund))).ShouldNotBeNull();
            stored.Status.ShouldBe(PaymentRefundStatusEnum.Succeeded);
            var savedRevision = stored.ShouldBeAssignableTo<IRevisioned>().Revision;
            savedRevision.ShouldNotBeNullOrEmpty();
            if (settledRefundRevision != null) savedRevision.ShouldBe(settledRefundRevision);
            settledRefundRevision = savedRevision;
        }

        var settled = await Read(pending);
        settled.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        settled.Revision.ShouldNotBeNullOrEmpty();
        var refunded = await Read(paid);
        refunded.RefundedAmount.ShouldBe(7m);
        refunded.ReservedRefundAmount.ShouldBe(0m);
        refunded.Revision.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task LegacyAmountsAreSeparatedAndMigrationCanResume()
    {
        var (clientSn, _) = await Reserve();
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var collection = work.DbContext.Collection<Payment>();
        await collection.UpdateOneAsync(x => x.ClientSn == clientSn, Builders<Payment>.Update
            .Unset(x => x.RequestNo).Unset(x => x.ReservedRefundAmount).Set(x => x.RefundedAmount, 7m)
            .Set(x => x.TenantCode, null!));
        await work.DbContext.Collection<PaymentRefund>().UpdateOneAsync(x => x.ClientSn == clientSn,
            Builders<PaymentRefund>.Update.Unset(x => x.TenantCode));
        var migration = new _639330080519938554_payment_attempts();
        await migration.UpgradeAsync(work);
        await migration.UpgradeAsync(work);
        var migrated = await Read(clientSn);
        migrated.RequestNo.ShouldBe(clientSn);
        migrated.RefundedAmount.ShouldBe(0m);
        migrated.ReservedRefundAmount.ShouldBe(7m);
        migrated.RemainingRefundableAmount.ShouldBe(3m);
    }
}
