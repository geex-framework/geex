using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Authorization;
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
using Shouldly;

namespace Geex.Tests.FeatureTests;

public partial class PaymentsLifecycleTests
{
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
        async Task<(string ClientSn, string Url)> Prepare(string code)
        {
            using var _ = tenant.Change(code);
            var paymentUrl = new Uri(resolver.GetPaymentNotifyUrl());
            var refundUrl = new Uri(resolver.GetRefundNotifyUrl());
            QueryHelpers.ParseQuery(paymentUrl.Query)["__tenant"].ToString().ShouldBe(code);
            QueryHelpers.ParseQuery(refundUrl.Query)["__tenant"].ToString().ShouldBe(code);
            var clientSn = (await Start(Charge(), new Channel(), code)).Payment.ClientSn;
            using var receipt = await client.PostAsJsonAsync(paymentUrl.PathAndQuery, new { clientSn, transactionId = "paid" });
            receipt.StatusCode.ShouldBe(HttpStatusCode.OK);
            await Refund(new CreatePaymentRefundRequest { ClientSn = clientSn, Amount = 4m, RefundRequestNo = refundRequestNo }, new Channel(), code);
            return (clientSn, refundUrl.PathAndQuery);
        }
        var one = await Prepare($"a +&{NextNo()}");
        var two = await Prepare($"b-{NextNo()}");
        using var success = await client.PostAsJsonAsync(one.Url, new { refundRequestNo, status = "Succeeded" });
        success.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Read(one.ClientSn)).RefundedAmount.ShouldBe(4m);
        (await Read(two.ClientSn)).ReservedRefundAmount.ShouldBe(4m);
        using var failed = await client.PostAsJsonAsync(two.Url, new { refundRequestNo, status = "Failed" });
        failed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Read(two.ClientSn)).RemainingRefundableAmount.ShouldBe(10m);
        (await Read(one.ClientSn)).RemainingRefundableAmount.ShouldBe(6m);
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

    private async Task<IPayment> Read(string clientSn)
    {
        using var scope = ScopedService.CreateScope();
        var payment = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Request(new GetPaymentRequest(clientSn));
        return payment.ShouldNotBeNull();
    }

    [Fact]
    public async Task AttemptNoReplaysOriginalPrepayAndAllowsAnotherAttemptForOrder()
    {
        var channel = new Channel();
        var request = Charge() with { AuthCode = "test" };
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
        var refund = new CreatePaymentRefundRequest { ClientSn = first, RefundRequestNo = NextNo(), Amount = 3m };
        await Refund(refund, channel, firstTenant);
        await Should.ThrowAsync<BusinessException>(() => Refund(refund, channel, secondTenant));
        await Refund(refund with { ClientSn = second }, channel, secondTenant);
        channel.Refunds.ShouldBe(2);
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
        var refund = new CreatePaymentRefundRequest { ClientSn = clientSn, Amount = 6m, RefundRequestNo = NextNo() };
        var refunds = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => Refund(refund, channel))));
        refunds.Select(x => x.Id).Distinct().Count().ShouldBe(1);
        await Should.ThrowAsync<BusinessException>(() => Refund(refund with { Amount = 1m }, channel));
        channel.Refunds.ShouldBe(1);
        (await Read(clientSn)).ReservedRefundAmount.ShouldBe(6m);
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
                await Refund(new CreatePaymentRefundRequest { ClientSn = clientSn, Amount = 7m, RefundRequestNo = NextNo() }, channel);
                return true;
            }
            catch (BusinessException ex)
            {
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
        var refund = new CreatePaymentRefundRequest { ClientSn = clientSn, Amount = 6m, RefundRequestNo = NextNo() };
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
        var refund = new CreatePaymentRefundRequest { ClientSn = clientSn, Amount = 10m, RefundRequestNo = NextNo() };
        (await Refund(refund, channel)).Status.ShouldBe(PaymentRefundStatusEnum.Failed);
        (await Refund(refund, channel)).Status.ShouldBe(PaymentRefundStatusEnum.Failed);
        channel.Refunds.ShouldBe(1);
        (await Read(clientSn)).RemainingRefundableAmount.ShouldBe(10m);
        await Refund(refund with { RefundRequestNo = NextNo() }, new Channel { InitialRefundState = PaymentRefundStatusEnum.Succeeded });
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

    [Fact]
    public async Task LateNotificationRequiresPermissionAndFreshMatchingReceipt()
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var clientSn = (await work.Request(Charge())).Payment.ClientSn;
        await work.Request(new ClosePaymentRequest(clientSn));
        var username = $"review_{NextNo()}";
        var user = await work.Request(new CreateUserRequest
        {
            Username = username, Nickname = username, Password = "TestReview123!", IsEnable = true, RoleIds = [], OrgCodes = []
        });
        await work.SaveChanges();

        using var anonymous = AnonymousClient;
        using var receipt = await anonymous.PostAsJsonAsync("/payments/notify/shouqianba", new { clientSn, transactionId = "late" });
        receipt.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var check = ScopedService.CreateScope())
        {
            var handler = WithChannel(check, new Channel
            {
                Receipt = new PaymentQueryResult { Status = PaymentStatusEnum.Succeeded, TransactionId = "another" }
            });
            await handler.Handle(new SyncPaymentRequest(clientSn), default);
            await Should.ThrowAsync<BusinessException>(() => handler.Handle(new ConfirmPaymentReviewRequest(clientSn), default));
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
            mutation($clientSn: String!) {
              confirmPaymentReview(clientSn: $clientSn) {
                requestNo clientSn status reviewReason reviewStartedAt reviewConfirmedAt paidAt transactionId
              }
            }
            """;
        var variables = new { clientSn };
        using var actor = UserClient(username);
        using var denied = await actor.PostAsJsonAsync("/graphql", new { query = mutation, variables });
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Read(clientSn)).Status.ShouldBe(PaymentStatusEnum.ReviewRequired);

        using (var permissions = ScopedService.CreateScope())
        {
            var permission = PaymentsPermission.ConfirmReview.Value;
            permission.ShouldBe("Payments_mutation_confirmPaymentReview");
            await permissions.ServiceProvider.GetRequiredService<IRbacEnforcer>().SetPermissionsAsync(user.Id, [permission]);
            await permissions.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChanges();
        }
        var (allowed, _) = await actor.PostGqlRequest(mutation, variables);
        allowed["data"]!["confirmPaymentReview"]!["status"]!.GetValue<string>().ShouldBe("Succeeded");
        var confirmed = await Read(clientSn);
        confirmed.RemainingRefundableAmount.ShouldBe(10m);
        confirmed.ReviewConfirmedAt.ShouldNotBeNull();
        confirmed.PaidAt.ShouldNotBeNull();
        confirmed.TransactionId.ShouldBe("late");
        await actor.PostGqlRequest(mutation, variables);
        (await Read(clientSn)).PaidAt.ShouldBe(confirmed.PaidAt);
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
        var handler = ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider, (IEnumerable<IPaymentProvider>)[mock]);
        var result = await handler.Handle(new SyncPaymentRefundRequest(refund), default);
        await work.SaveChanges();
        result.Status.ShouldBe(PaymentRefundStatusEnum.Failed);
        (await Read(clientSn)).RemainingRefundableAmount.ShouldBe(10m);
    }

    [Fact]
    public async Task LegacyAmountsAreSeparatedAndMigrationCanResume()
    {
        var (clientSn, _) = await Reserve();
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var collection = work.DbContext.Collection<Payment>();
        await collection.UpdateOneAsync(x => x.ClientSn == clientSn, Builders<Payment>.Update
            .Unset(x => x.RequestNo).Unset(x => x.ReservedRefundAmount).Set(x => x.RefundedAmount, 7m));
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
