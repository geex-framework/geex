using System.Net;
using System.Net.Http.Json;
using Geex.Extensions.Mocking.Core.Decorators;
using Geex.Extensions.Mocking.Core.Entities;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Core.Handlers;
using Geex.Extensions.Payments.Core.Providers;
using Geex.Extensions.Payments.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public partial class PaymentsLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefundSyncRequiresReviewedId(bool explicitNull)
    {
        var (sn, refundRequestNo) = await Reserve();
        var before = await Read(sn);
        using var admin = SuperAdminClient;
        const string operation = """
            mutation Sync($request: SyncPaymentRefundRequest!) {
              syncPaymentRefund(request: $request) { id }
            }
            """;
        object request = explicitNull ? new { refundRequestNo, expectedId = (string?)null } : new { refundRequestNo };
        var (result, _) = await admin.PostGqlRequest(operation, new { request }, ignoreError: true);
        result["data"]?["syncPaymentRefund"].ShouldBeNull();
        result["errors"].ShouldNotBeNull();
        (await Read(sn)).Revision.ShouldBe(before.Revision);
    }

    private static Task<IPayment> CancelReviewed(PaymentHandler handler, string clientSn, string revision, bool revoke)
        => revoke ? handler.Handle(new RevokePaymentRequest(clientSn, revision), default)
            : handler.Handle(new ClosePaymentRequest(clientSn, revision), default);

    [Theory]
    [InlineData("closePayment")]
    [InlineData("revokePayment")]
    public async Task PaymentCancellationGraphQlRequiresOriginalRevision(string field)
    {
        var payment = (await Start(Charge(), new Channel())).Payment;
        using var admin = SuperAdminClient;
        var omitted = $$"""mutation { {{field}}(request: { clientSn: "{{payment.ClientSn}}" }) { id } }""";
        var (missing, _) = await admin.PostGqlRequest(omitted, new { }, ignoreError: true);
        missing["errors"].ShouldNotBeNull();
        missing["data"]?[field].ShouldBeNull();

        var query = $$"""mutation { {{field}}(request: { clientSn: "{{payment.ClientSn}}", revision: "stale" }) { id } }""";
        using var response = await admin.PostAsJsonAsync("/graphql", new { query });
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var (rejected, _) = await response.ParseGraphQLResponse(ignoreError: true);
        rejected["errors"]![0]!["extensions"]!["reason"]!.GetValue<string>().ShouldBe("RevisionChanged");
        (await Read(payment.ClientSn)).Revision.ShouldBe(payment.Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaymentCancellationRejectsStaleConfirmationBeforeSending(bool revoke)
    {
        using var setup = ScopedService.CreateScope();
        var work = setup.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Virtual }, NextNo(), new PaymentsModuleOptions(), work);
        await work.SaveChanges();
        var revision = payment.Revision;
        payment.MarkPaying("prepay");
        await work.SaveChanges();
        payment.Revision.ShouldNotBe(revision);
        using var scope = ScopedService.CreateScope();
        var channel = new Channel { Cancellation = new() { Success = true } };
        var error = await Record.ExceptionAsync(() => CancelReviewed(WithChannel(scope, channel), payment.ClientSn, revision, revoke));
        channel.Cancels.ShouldBe(0);
        error.ShouldBeOfType<WriteConflictException>().Reason.ShouldBe(WriteConflictReason.RevisionChanged);
        (await Read(payment.ClientSn)).Revision.ShouldBe(payment.Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaymentCancellationClaimsBeforeCompetingRequest(bool revoke)
    {
        var payment = (await Start(Charge(), new Channel())).Payment;
        var competitor = new Channel { Cancellation = new() { Success = true } };
        Exception? conflict = null;
        var channel = new Channel
        {
            Cancellation = new() { Success = true },
            BeforeCancel = async () =>
            {
                using var second = ScopedService.CreateScope();
                var handler = WithChannel(second, competitor);
                conflict = await Record.ExceptionAsync(() => CancelReviewed(handler, payment.ClientSn, payment.Revision, !revoke));
            }
        };
        using var first = ScopedService.CreateScope();
        var winner = WithChannel(first, channel);
        await CancelReviewed(winner, payment.ClientSn, payment.Revision, revoke);
        await winner.Uow.SaveChanges();
        channel.Cancels.ShouldBe(1);
        competitor.Cancels.ShouldBe(0);
        conflict.ShouldBeOfType<WriteConflictException>().Reason.ShouldBe(WriteConflictReason.RevisionChanged);
        (await Read(payment.ClientSn)).Status.ShouldBe(revoke ? PaymentStatusEnum.Revoked : PaymentStatusEnum.Closed);
    }

    [Fact]
    public async Task PaymentCancellationTimeoutRequiresFreshChannelEvidenceBeforeRetry()
    {
        var payment = await ExpiredClaim();
        var sn = payment.ClientSn;
        using var scope = ScopedService.CreateScope();
        var timeout = new Channel { BeforeCancel = () => throw new TimeoutException() };
        await Should.ThrowAsync<TimeoutException>(() => CancelReviewed(WithChannel(scope, timeout), sn, payment.Revision, true));
        timeout.Cancels.ShouldBe(1);

        var held = await Read(sn);
        held.Revision.ShouldNotBe(payment.Revision);
        var available = new Channel
        {
            Receipt = new() { Status = PaymentStatusEnum.Pending, CanCancel = true },
            Cancellation = new() { Success = true }
        };
        using (var retry = ScopedService.CreateScope())
        {
            var handler = WithChannel(retry, available);
            await handler.ResolveExpired(sn, default);
            await handler.Uow.SaveChanges();
            await Should.ThrowAsync<WriteConflictException>(() => CancelReviewed(handler, sn, held.Revision, false));
        }
        available.Cancels.ShouldBe(0);
        var rows = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().DbContext.Collection<Payment>();
        var aged = await rows.UpdateOneAsync(x => x.Id == payment.Id, Builders<Payment>.Update
            .Set("Cancellation.StartedAt", DateTimeOffset.UtcNow.AddMinutes(-10)));
        aged.ModifiedCount.ShouldBe(1);
        foreach (var probe in new[] { new Channel { Receipt = new() { Status = PaymentStatusEnum.Pending } }, available })
        {
            using var sync = ScopedService.CreateScope();
            var handler = WithChannel(sync, probe);
            await handler.Handle(new SyncPaymentRequest(sn), default);
            await handler.Uow.SaveChanges();
            probe.Cancels.ShouldBe(0);
            if (probe != available) (await Read(sn)).Revision.ShouldBe(held.Revision);
        }
        var reviewed = await Read(sn);
        reviewed.Revision.ShouldNotBe(held.Revision);
        await CancelReviewed(WithChannel(scope, available), sn, reviewed.Revision, false);
        (await Read(sn)).Status.ShouldBe(PaymentStatusEnum.Closed);
        available.Cancels.ShouldBe(1);
    }

    [Fact]
    public async Task PaymentCancellationCannotOverwriteAnEarlierCommittedCharge()
    {
        var payment = (await Start(Charge(), new Channel())).Payment;
        var channel = new Channel
        {
            Cancellation = new() { Success = true },
            BeforeCancel = async () =>
            {
                using var receipt = ScopedService.CreateScope();
                var work = receipt.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await work.Request(new CompletePaymentRequest(payment.ClientSn, "confirmed"));
                await work.SaveChanges();
            }
        };
        using var scope = ScopedService.CreateScope();
        await Should.ThrowAsync<WriteConflictException>(() =>
            CancelReviewed(WithChannel(scope, channel), payment.ClientSn, payment.Revision, false));
        var saved = await Read(payment.ClientSn);
        saved.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        saved.TransactionId.ShouldBe("confirmed");
        channel.Cancels.ShouldBe(1);
    }

    [Theory]
    [InlineData("another", "$clientSn$")]
    [InlineData("local", "someone-else")]
    public async Task PaymentCancellationKeepsMismatchedChannelReplyUnresolved(string terminal, string client)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba }, NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkPaying("order");
        await work.SaveChanges();

        using var first = new HttpClient(new LocalReply($$"""
            {"result_code":"200","biz_response":{"result_code":"CANCEL_SUCCESS",
              "data":{"client_sn":"{{client}}","terminal_sn":"{{terminal}}" } } }
            """));
        await Should.ThrowAsync<BusinessException>(() =>
            CancelReviewed(ShouqianbaHandler(scope, first), payment.ClientSn, payment.Revision, false));
        var pending = await Read(payment.ClientSn, tenant);
        pending.Status.ShouldBe(PaymentStatusEnum.Paying);
        var repeated = new LocalReply("""{"result_code":"200","biz_response":{"result_code":"CANCEL_SUCCESS"}}""");
        using var second = new HttpClient(repeated);
        var error = await Record.ExceptionAsync(() =>
            CancelReviewed(ShouqianbaHandler(scope, second), payment.ClientSn, pending.Revision, true));
        repeated.RequestBody.ShouldBeNull();
        error.ShouldBeOfType<WriteConflictException>();
        (await Read(payment.ClientSn, tenant)).Revision.ShouldBe(pending.Revision);
    }

    [Fact]
    public async Task PaymentCancellationInterruptedVirtualChannelCanBeReconciled()
    {
        var payment = (await Start(Charge(), new Channel())).Payment;
        var sn = payment.ClientSn;
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var interrupted = new Channel { BeforeCancel = () => throw new TimeoutException() };
        await Should.ThrowAsync<TimeoutException>(() => CancelReviewed(WithChannel(scope, interrupted), sn, payment.Revision, false));
        var held = await Read(sn);
        var virtualChannel = WithChannel(scope, new VirtualTransactionPaymentProvider(work, new PaymentsModuleOptions()));
        await work.DbContext.Collection<Payment>().UpdateOneAsync(x => x.Id == payment.Id, Builders<Payment>.Update
            .Set("Cancellation.StartedAt", DateTimeOffset.UtcNow.AddMinutes(-10)));
        await virtualChannel.Handle(new SyncPaymentRequest(sn), default);
        await work.SaveChanges();
        var reviewed = await Read(sn);
        reviewed.Revision.ShouldNotBe(held.Revision);
        await CancelReviewed(virtualChannel, sn, reviewed.Revision, false);
        (await Read(sn)).Status.ShouldBe(PaymentStatusEnum.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaymentCancellationPersistsMockReceiptEvenIfCallerAbandonsItsWork(bool revoke)
    {
        string sn;
        var unrelated = NextNo();
        using (var scope = ScopedService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            _ = new Payment(Charge(), unrelated, new PaymentsModuleOptions(), work);
            var mock = new MockPaymentProvider(new Channel(), work, new PaymentHttpContext());
            var handler = WithChannel(scope, mock);
            var payment = (await handler.Handle(Charge(), default)).Payment;
            sn = payment.ClientSn;
            await CancelReviewed(handler, sn, payment.Revision, revoke);
        }

        using var check = ScopedService.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        reader.Query<Payment>().Any(x => x.ClientSn == unrelated).ShouldBeFalse();
        var expected = revoke ? PaymentStatusEnum.Revoked : PaymentStatusEnum.Closed;
        (await Read(sn)).Status.ShouldBe(expected);
        reader.Query<MockPaymentTransaction>().Single(x => x.ClientSn == sn).ToPaymentStatus().ShouldBe(expected);
    }
}
