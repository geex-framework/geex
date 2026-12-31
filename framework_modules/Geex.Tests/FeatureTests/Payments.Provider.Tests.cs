using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Core.Handlers;
using Geex.Extensions.Payments.Core.Providers.Shouqianba;
using Geex.Extensions.Payments.Events;
using Geex.Extensions.Payments.Requests;
using Geex.Extensions.Settings;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public partial class PaymentsLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VirtualPrepayCallbackFollowsCommittedAttempt(bool failNextField)
    {
        using var client = SuperAdminClient;
        var options = ScopedService.GetRequiredService<PaymentsModuleOptions>();
        var previous = options.VirtualTransactionSimulateCallbacks;
        var number = NextNo();
        var next = failNextField ? """invalid: createPayment(request: {requestNo:"invalid", amount:0, subject:"Invalid"}) { payment { id } }""" : "";
        try
        {
            options.VirtualTransactionSimulateCallbacks = true;
            var (result, _) = await client.PostGqlRequest($$"""
                mutation {
                  createPayment(request: {requestNo:"{{number}}", amount:10, subject:"Virtual sale"}) { payment { id } }
                  {{next}}
                }
                """, ignoreError: failNextField);
            if (failNextField)
            {
                var error = Assert.Single(result["errors"]!.AsArray())!;
                error["path"]![0]!.GetValue<string>().ShouldBe("invalid");
                error["extensions"]!["code"]!.GetValue<string>().ShouldBe("VALIDATION_ERROR");
            }
            else result["data"]!["createPayment"]!["payment"]!["id"].ShouldNotBeNull();
        }
        finally
        {
            options.VirtualTransactionSimulateCallbacks = previous;
        }

        using var scope = ScopedService.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var saved = reader.Query<Payment>().Single(p => p.RequestNo == number);
        saved.PrepayId.ShouldBe($"virtual-prepay-{saved.ClientSn}");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var current = await Read(saved.ClientSn);
        while (current.Status == PaymentStatusEnum.Paying && timer.Elapsed < TimeSpan.FromSeconds(8))
        {
            await Task.Delay(100);
            current = await Read(saved.ClientSn);
        }
        current.Status.ShouldBe(PaymentStatusEnum.Succeeded);
        current.TransactionId.ShouldBe(saved.PrepayId);
    }

    [Theory]
    [InlineData("0.005")]
    [InlineData("100000000")]
    [InlineData("79228162514264337593543950335")]
    public async Task ShouqianbaRejectsUnrepresentablePaymentBeforeRegistration(string amount)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        await work.SaveChanges();
        var request = Charge() with
        {
            Amount = decimal.Parse(amount, CultureInfo.InvariantCulture),
            Provider = PaymentProviderEnum.Shouqianba,
        };
        var reply = new LocalReply("""{"result_code":"200","biz_response":{"result_code":"PRECREATE_SUCCESS","data":{"client_sn":"$clientSn$","total_amount":"9999999999","sn":"order"}}}""");
        using var http = new HttpClient(reply);
        var handler = ShouqianbaHandler(scope, http);
        var error = await Record.ExceptionAsync(() => handler.Handle(request, default));
        using var check = ScopedService.CreateScope();
        using var current = check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        reader.Query<Payment>().Any(x => x.RequestNo == request.RequestNo).ShouldBeFalse();
        reply.RequestBody.ShouldBeNull();
        error.ShouldBeOfType<RequestNotRegisteredException>().RequestNo.ShouldBe(request.RequestNo);

        var result = await handler.Handle(request with { Amount = 99_999_999.99m }, default);
        await work.SaveChanges();
        reply.RequestBody!["total_amount"]!.GetValue<string>().ShouldBe("9999999999");
        (await Read(result.Payment.ClientSn, tenant)).Amount.ShouldBe(99_999_999.99m);
    }

    [Theory]
    [InlineData("0.005")]
    [InlineData("100000000")]
    public async Task ShouqianbaRejectsUnrepresentableRefundBeforeReserving(string amount)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba, Amount = 99_999_999.99m },
            NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkSucceeded("trade");
        await work.SaveChanges();
        var request = new CreatePaymentRefundRequest
        {
            ClientSn = payment.ClientSn, Revision = payment.Revision, RefundRequestNo = NextNo(), Amount = decimal.Parse(amount, CultureInfo.InvariantCulture),
        };
        var reply = new LocalReply("""{"result_code":"200","biz_response":{"result_code":"REFUND_IN_PROGRESS"}}""");
        using var http = new HttpClient(reply);
        var handler = ShouqianbaHandler(scope, http);
        var error = await Record.ExceptionAsync(() => handler.Handle(request, default));
        (await Read(payment.ClientSn, tenant)).ReservedRefundAmount.ShouldBe(0m);
        reply.RequestBody.ShouldBeNull();
        error.ShouldBeOfType<RequestNotRegisteredException>().RequestNo.ShouldBe(request.RefundRequestNo);
        using var check = ScopedService.CreateScope();
        using var current = check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        reader.Query<PaymentRefund>().Any(x => x.RefundRequestNo == request.RefundRequestNo).ShouldBeFalse();

        await handler.Handle(request with { Amount = 0.0100m }, default);
        await work.SaveChanges();
        reply.RequestBody!["refund_amount"]!.GetValue<string>().ShouldBe("1");
        (await Read(payment.ClientSn, tenant)).ReservedRefundAmount.ShouldBe(0.01m);
    }

    [Fact]
    public async Task ShouqianbaAmountRulesDoNotInvalidateExistingAttemptsOrVirtualAmounts()
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var request = Charge() with { Provider = PaymentProviderEnum.Shouqianba, Amount = 0.005m };
        var payment = new Payment(request, NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkPaying("saved");
        await work.SaveChanges();
        var channel = new Channel();
        var replay = await Start(request, channel);
        replay.Prepay.PrepayId.ShouldBe("saved");
        channel.Charges.ShouldBe(0);

        var clientSn = await Paid(request: Charge() with { Amount = 0.005m });
        await Refund(new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = NextNo(), Amount = 0.005m }, channel);
        channel.Refunds.ShouldBe(1);
        (await Read(clientSn)).ReservedRefundAmount.ShouldBe(0.005m);
    }

    [Fact]
    public async Task RefundLimitAppliesOnlyToNewAttemptsAndLegacyNumbersStillReplay()
    {
        var clientSn = await Paid();
        var channel = new Channel();
        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = NextNo(), Amount = 1m };
        await Should.ThrowAsync<BusinessException>(() => Refund(request with { RefundRequestNo = request.RefundRequestNo + "1" }, channel));
        channel.Refunds.ShouldBe(0);
        var refund = await Refund(request, channel);
        var legacy = $"REF{ObjectId.GenerateNewId()}";
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await work.DbContext.Collection<PaymentRefund>().UpdateOneAsync(x => x.Id == refund.Id,
            Builders<PaymentRefund>.Update.Set(x => x.RefundRequestNo, legacy));
        var replayed = await Refund(request with { RefundRequestNo = legacy }, channel);
        replayed.Id.ShouldBe(refund.Id);
        channel.Refunds.ShouldBe(1);
        (await work.Request(new GetPaymentRefundRequest(legacy)))!.Id.ShouldBe(refund.Id);
    }

    [Fact]
    public async Task ShouqianbaDistinguishesBusinessResultFromTransportReceipt()
    {
        using var http = new HttpClient(new LocalReply("""
            {"result_code":"200","biz_response":{"result_code":"REFUND_SUCCESS","data":{"sn":"ref-1","status":"SUCCESS","client_sn":"pay-1"}}}
            """));
        var client = new ShouqianbaApiClient(http, new PaymentsModuleOptions { ApiDomain = "https://local.invalid" });
        var response = await client.PostAsync<ShouqianbaRefundData>("upay/v2/refund", new { refund_request_no = "local" },
            new ShouqianbaCredentials { TerminalSn = "local", TerminalKey = "test-only" }, default);
        response.ResultCode.ShouldBe("REFUND_SUCCESS");
        response.BizResponse!.Sn.ShouldBe("ref-1");
        response.BizResponse.ClientSn.ShouldBe("pay-1");
    }

    [Theory]
    [InlineData("PAID", "1001", "trade", true)]
    [InlineData("PAID", null, "trade", true)]
    [InlineData("PAID", "1000", null, true)]
    [InlineData("PAID", "1000", "trade", false)]
    [InlineData("REFUNDED", "1000", "trade", true)]
    public async Task ShouqianbaReviewRequiresAConfirmedMatchingPayment(
        string orderStatus, string? totalAmount, string? tradeNo, bool includeClientSn)
    {
        var tenant = NextNo();
        var clientSn = NextNo();
        using var scope = ScopedService.CreateScope();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba }, clientSn, new PaymentsModuleOptions(), work);
        payment.MarkClosed();
        payment.MarkSucceeded("trade");
        await work.SaveChanges();

        HttpClient Query(string state, string? amount, string? transaction, string? sn)
        {
            var query = new
            {
                result_code = "200",
                biz_response = new
                {
                    result_code = "SUCCESS",
                    data = new { client_sn = sn, sn = "order", trade_no = transaction, total_amount = amount, status = "SUCCESS", order_status = state }
                }
            };
            return new HttpClient(new LocalReply(System.Text.Json.JsonSerializer.Serialize(query)));
        }

        var request = new ConfirmPaymentReviewRequest(clientSn, payment.Revision);
        using var invalid = Query(orderStatus, totalAmount, tradeNo, includeClientSn ? clientSn : null);
        await Should.ThrowAsync<BusinessException>(() => ShouqianbaHandler(scope, invalid).Handle(request, default));
        work.DbContext.DomainEvents.OfType<PaymentSucceededEvent>().ShouldBeEmpty();
        await work.SaveChanges();
        var pending = await Read(clientSn, tenant);
        pending.Status.ShouldBe(PaymentStatusEnum.ReviewRequired);
        pending.ReviewConfirmedAt.ShouldBeNull();
        pending.PaidAt.ShouldBeNull();

        using var valid = Query("PAID", "1000", "trade", clientSn);
        await ShouqianbaHandler(scope, valid).Handle(request, default);
        work.DbContext.DomainEvents.OfType<PaymentSucceededEvent>().ShouldHaveSingleItem();
        await work.SaveChanges();
        (await Read(clientSn, tenant)).Status.ShouldBe(PaymentStatusEnum.Succeeded);
    }

    [Theory]
    [InlineData("REFUND_ERROR")]
    [InlineData("UPAY_REFUND_ORDER_NOOP")]
    public async Task ShouqianbaUncertainRefundKeepsReservationUntilQuery(string result)
    {
        var initial = result == "REFUND_ERROR"
            ? """{"result_code":"REFUND_ERROR"}"""
            : """{"result_code":"FAIL","error_code":"UPAY_REFUND_ORDER_NOOP"}""";
        var (clientSn, refund) = await RequestShouqianbaRefund(initial, "SUCCESS", "PARTIAL_REFUNDED");
        refund.Status.ShouldBe(PaymentRefundStatusEnum.Succeeded);
        var settled = await Read(clientSn, refund.TenantCode);
        settled.ReservedRefundAmount.ShouldBe(0m);
        settled.RefundedAmount.ShouldBe(7m);
        settled.RemainingRefundableAmount.ShouldBe(3m);
    }

    [Theory]
    [InlineData("FAIL_CANCELED", null, false)]
    [InlineData("ABORTED", "701", true)]
    public async Task InconclusiveFailureHoldsTheFundsUntilMatchingReceipt(string status, string? amount, bool success)
    {
        var (sn, refund) = await RequestShouqianbaRefund("""{"result_code":"REFUND_IN_PROGRESS"}""", status, "PAID", amount);
        refund.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        var pending = await Read(sn, refund.TenantCode);
        pending.ReservedRefundAmount.ShouldBe(7m);
        pending.RemainingRefundableAmount.ShouldBe(3m);
        for (var i = 0; i < 2; i++)
        {
            using var scope = ScopedService.CreateScope();
            using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(refund.TenantCode);
            using var http = new HttpClient(RefundReply(sn, "SUCCESS", "700", success ? "300" : "1000",
                success ? "SUCCESS" : status, success ? "PARTIAL_REFUNDED" : "PAID"));
            var handler = ShouqianbaHandler(scope, http);
            var receipt = await handler.Handle(new SyncPaymentRefundRequest(refund.RefundRequestNo), default);
            receipt.Status.ShouldBe(success ? PaymentRefundStatusEnum.Succeeded : PaymentRefundStatusEnum.Failed);
            await handler.Uow.SaveChanges();
        }
        var final = await Read(sn, refund.TenantCode);
        final.ReservedRefundAmount.ShouldBe(0m);
        final.RefundedAmount.ShouldBe(success ? 7m : 0m);
        final.RemainingRefundableAmount.ShouldBe(success ? 3m : 10m);
    }

    [Theory]
    [InlineData("FAIL_CANCELED")]
    [InlineData("ABORTED")]
    public async Task ShouqianbaConfirmedFailureReleasesReservation(string status)
    {
        var (clientSn, refund) = await RequestShouqianbaRefund("""{"result_code":"REFUND_IN_PROGRESS"}""", status, "PAID");
        refund.Status.ShouldBe(PaymentRefundStatusEnum.Failed);
        var settled = await Read(clientSn, refund.TenantCode);
        settled.ReservedRefundAmount.ShouldBe(0m);
        settled.RefundedAmount.ShouldBe(0m);
        settled.RemainingRefundableAmount.ShouldBe(10m);
    }

    [Theory]
    [InlineData(null, "trade")]
    [InlineData("701", "trade")]
    [InlineData("700", "unrelated")]
    public async Task ShouqianbaMismatchedRefundReceiptKeepsReservation(string? amount, string tradeNo)
    {
        var (clientSn, refund) = await RequestShouqianbaRefund(
            """{"result_code":"REFUND_IN_PROGRESS"}""", "SUCCESS", "PARTIAL_REFUNDED", amount, tradeNo);
        refund.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        var pending = await Read(clientSn, refund.TenantCode);
        pending.ReservedRefundAmount.ShouldBe(7m);
        pending.RefundedAmount.ShouldBe(0m);
        pending.RemainingRefundableAmount.ShouldBe(3m);
    }

    [Fact]
    public async Task ShouqianbaPartialRefundRequiresThisAttemptsAmount()
    {
        var tenant = NextNo();
        var clientSn = NextNo();
        using var scope = ScopedService.CreateScope();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba }, clientSn, new PaymentsModuleOptions(), work);
        payment.MarkSucceeded("trade");
        await work.SaveChanges();

        var first = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = payment.Revision, RefundRequestNo = NextNo(), Amount = 3m };
        using var initial = new HttpClient(RefundReply(clientSn, "REFUND_SUCCESS", "300", "700"));
        (await ShouqianbaHandler(scope, initial).Handle(first, default)).Status.ShouldBe(PaymentRefundStatusEnum.Succeeded);
        var second = first with { Revision = (await Read(clientSn, tenant)).Revision, RefundRequestNo = NextNo(), Amount = 2m };
        using var incomplete = new HttpClient(RefundReply(clientSn, "REFUND_SUCCESS", null, "700"));
        var pending = await ShouqianbaHandler(scope, incomplete).Handle(second, default);
        pending.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        var saved = await Read(clientSn, tenant);
        saved.RefundedAmount.ShouldBe(3m);
        saved.ReservedRefundAmount.ShouldBe(2m);

        // 整单累计退款 500 分, 本次只有 200 分.
        var query = RefundReply(clientSn, "SUCCESS", "200", "500");
        using var lookup = new HttpClient(query);
        var latest = await ShouqianbaHandler(scope, lookup).Handle(new SyncPaymentRefundRequest(second.RefundRequestNo), default);
        query.RequestBody!["refund_request_no"]!.GetValue<string>().ShouldBe(second.RefundRequestNo);
        latest.Status.ShouldBe(PaymentRefundStatusEnum.Succeeded);
        await work.SaveChanges();
        var result = await Read(clientSn, tenant);
        result.RefundedAmount.ShouldBe(5m);
        result.ReservedRefundAmount.ShouldBe(0m);
        result.RemainingRefundableAmount.ShouldBe(5m);
    }

    private static LocalReply RefundReply(string clientSn, string resultCode, string? settlementAmount, string netAmount,
        string status = "SUCCESS", string orderStatus = "PARTIAL_REFUNDED", string tradeNo = "trade")
    {
        var response = new
        {
            result_code = "200",
            biz_response = new
            {
                result_code = resultCode,
                data = new
                {
                    client_sn = clientSn, sn = "order", trade_no = tradeNo, status, order_status = orderStatus,
                    total_amount = "1000", net_amount = netAmount, settlement_amount = settlementAmount,
                }
            }
        };
        return new LocalReply(JsonSerializer.Serialize(response,
            new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }));
    }

    [Theory]
    [InlineData("REFUND_FAIL")]
    [InlineData("FAIL")]
    public async Task InitialShouqianbaRejectionWithContradictoryAmountKeepsReservation(string code)
    {
        var tenant = NextNo();
        var clientSn = NextNo();
        using var scope = ScopedService.CreateScope();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var initial = JsonSerializer.Serialize(new
        {
            result_code = code,
            data = new { client_sn = clientSn, terminal_sn = "local", total_amount = "1000", trade_no = "trade", settlement_amount = "701" }
        });
        var refund = await SubmitShouqianbaRefund(scope, tenant, clientSn, initial);
        var stored = await Read(clientSn, tenant);
        stored.ReservedRefundAmount.ShouldBe(7m);
        stored.RefundedAmount.ShouldBe(0m);
        stored.RemainingRefundableAmount.ShouldBe(3m);
        refund.Status.ShouldBe(PaymentRefundStatusEnum.Processing);

        using var lookup = new HttpClient(RefundReply(clientSn, "SUCCESS", "700", "300"));
        var settled = await ShouqianbaHandler(scope, lookup).Handle(new SyncPaymentRefundRequest(refund.RefundRequestNo), default);
        settled.Status.ShouldBe(PaymentRefundStatusEnum.Succeeded);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChanges();
        var verified = await Read(clientSn, tenant);
        verified.ReservedRefundAmount.ShouldBe(0m);
        verified.RefundedAmount.ShouldBe(7m);
        verified.RemainingRefundableAmount.ShouldBe(3m);
    }

    [Theory]
    [InlineData("1.005", false)]
    [InlineData("100000000", false)]
    [InlineData("1.005", true)]
    public async Task LegacyShouqianbaAmountBlocksRefundBeforeDispatch(string total, bool recovering)
    {
        var tenant = NextNo();
        var clientSn = NextNo();
        using var scope = ScopedService.CreateScope();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var amount = decimal.Parse(total, CultureInfo.InvariantCulture);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba, Amount = amount },
            clientSn, new PaymentsModuleOptions(), work);
        payment.MarkSucceeded("trade");
        await work.SaveChanges();
        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = payment.Revision, RefundRequestNo = NextNo(), Amount = 1m };
        var reply = new LocalReply("""{"result_code":"200","biz_response":{"result_code":"REFUND_FAIL"}}""");
        using var submit = new HttpClient(reply);
        var handler = ShouqianbaHandler(scope, submit);
        if (recovering)
        {
            var refund = new PaymentRefund(payment, request, work);
            await work.SaveChanges();
            var failure = await Record.ExceptionAsync(() => handler.Handle(new SyncPaymentRefundRequest(request.RefundRequestNo), default));
            reply.RequestUri.ShouldBeNull();
            failure.ShouldBeOfType<BusinessException>();
            (await Read(clientSn, tenant)).ReservedRefundAmount.ShouldBe(1m);
            var storedRefund = await work.DbContext.Collection<PaymentRefund>().Find(x => x.Id == refund.Id).SingleAsync();
            storedRefund.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
            storedRefund.Dispatch.ShouldNotBeNull().StartedAt.ShouldBeNull();
            return;
        }
        var error = await Record.ExceptionAsync(() => handler.Handle(request, default));
        reply.RequestUri.ShouldBeNull();
        error.ShouldBeOfType<RequestNotRegisteredException>().RequestNo.ShouldBe(request.RefundRequestNo);
        var stored = await Read(clientSn, tenant);
        stored.Amount.ShouldBe(amount);
        stored.ReservedRefundAmount.ShouldBe(0m);
        (await work.DbContext.Collection<PaymentRefund>().Find(x => x.RefundRequestNo == request.RefundRequestNo).AnyAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task InitialShouqianbaRefundRejectionDoesNotRequireAQueryReceipt()
    {
        var tenant = NextNo();
        var clientSn = NextNo();
        using var scope = ScopedService.CreateScope();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var rejected = await SubmitShouqianbaRefund(scope, tenant, clientSn, """{"result_code":"REFUND_FAIL"}""");
        rejected.Status.ShouldBe(PaymentRefundStatusEnum.Failed);
        var stored = await Read(clientSn, tenant);
        stored.ReservedRefundAmount.ShouldBe(0m);
        stored.RefundedAmount.ShouldBe(0m);
        stored.RemainingRefundableAmount.ShouldBe(10m);
    }

    private async Task<IPaymentRefund> SubmitShouqianbaRefund(IServiceScope scope, string tenant, string clientSn, string initial)
    {
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba }, clientSn, new PaymentsModuleOptions(), work);
        payment.MarkSucceeded("trade");
        await work.SaveChanges();

        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = payment.Revision, RefundRequestNo = NextNo(), Amount = 7m };
        using var submit = new HttpClient(new LocalReply($$"""{"result_code":"200","biz_response":{{initial}}}"""));
        var handler = ShouqianbaHandler(scope, submit);
        var reserved = await handler.Handle(request, default);
        await work.SaveChanges();
        return reserved;
    }

    private async Task<(string ClientSn, IPaymentRefund Refund)> RequestShouqianbaRefund(
        string initial, string status, string orderStatus, string? settlementAmount = "700", string tradeNo = "trade")
    {
        var tenant = NextNo();
        var clientSn = NextNo();
        using var scope = ScopedService.CreateScope();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var reserved = await SubmitShouqianbaRefund(scope, tenant, clientSn, initial);
        reserved.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        (await Read(clientSn, tenant)).ReservedRefundAmount.ShouldBe(7m);
        var lookupReply = RefundReply(clientSn, "SUCCESS", settlementAmount, "300", status, orderStatus, tradeNo);
        using var lookup = new HttpClient(lookupReply);
        var result = await ShouqianbaHandler(scope, lookup).Handle(new SyncPaymentRefundRequest(reserved.RefundRequestNo), default);
        lookupReply.RequestBody!["refund_request_no"]!.GetValue<string>().ShouldBe(reserved.RefundRequestNo);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChanges();
        return (clientSn, result);
    }

    private static async Task ConfigureShouqianba(IUnitOfWork work, string tenant, bool setOperator = true, bool setPayway = true)
    {
        var settings = work.ServiceProvider.GetRequiredService<ISettingService>();
        await settings.SetAsync(PaymentsSettings.TerminalSn, SettingScopeEnumeration.Tenant, tenant, "local");
        await settings.SetAsync(PaymentsSettings.TerminalKey, SettingScopeEnumeration.Tenant, tenant, "test-only");
        if (setOperator) await settings.SetAsync(PaymentsSettings.Operator, SettingScopeEnumeration.Tenant, tenant, "cashier");
        if (setPayway) await settings.SetAsync(PaymentsSettings.PrecreatePayway, SettingScopeEnumeration.Tenant, tenant, "2");
    }

    private static PaymentHandler ShouqianbaHandler(IServiceScope scope, HttpClient http)
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var client = new ShouqianbaApiClient(http, new PaymentsModuleOptions
        {
            ApiDomain = "https://local.invalid",
            ShouqianbaPublicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())
        });
        var provider = ActivatorUtilities.CreateInstance<ShouqianbaPaymentProvider>(scope.ServiceProvider, client);
        return ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider, (IEnumerable<IPaymentProvider>)[provider]);
    }

    private sealed class LocalReply(string body) : HttpMessageHandler
    {
        public JsonNode? RequestBody { get; private set; }
        public Uri? RequestUri { get; private set; }
        public string? Authorization { get; private set; }
        public string? RawBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            RawBody = await request.Content!.ReadAsStringAsync(token);
            RequestBody = JsonNode.Parse(RawBody);
            var response = body.Replace("$clientSn$", RequestBody?["client_sn"]?.GetValue<string>());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) };
        }
    }
}
