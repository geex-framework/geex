using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Geex.Extensions.Mocking.Core.Decorators;
using Geex.Extensions.Mocking.Core.Entities;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Core.Handlers;
using Geex.Extensions.Payments.Core.Providers.Shouqianba;
using Geex.Extensions.Payments.Requests;
using Geex.Extensions.Settings;
using Geex.MultiTenant;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public partial class PaymentsLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingChannelSettingsDoNotRegisterPaymentOrReserveRefund(bool refund)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var request = Charge() with { Provider = PaymentProviderEnum.Shouqianba };
        var reply = new LocalReply("{}");
        using var http = new HttpClient(reply);
        var handler = ShouqianbaHandler(scope, http);
        if (refund)
        {
            var payment = new Payment(request, NextNo(), new PaymentsModuleOptions(), work);
            payment.MarkSucceeded("trade");
            await work.SaveChanges();
            var attempt = new CreatePaymentRefundRequest { ClientSn = payment.ClientSn, Revision = payment.Revision, RefundRequestNo = NextNo(), Amount = 3m };
            await Should.ThrowAsync<BusinessException>(() => handler.Handle(attempt, default));
            (await Read(payment.ClientSn, tenant)).ReservedRefundAmount.ShouldBe(0m);
            using var check = ScopedService.CreateScope();
            using var current = check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<PaymentRefund>()
                .Any(x => x.RefundRequestNo == attempt.RefundRequestNo).ShouldBeFalse();
        }
        else
        {
            await Should.ThrowAsync<BusinessException>(() => handler.Handle(request, default));
            using var check = ScopedService.CreateScope();
            using var current = check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Payment>()
                .Any(x => x.RequestNo == request.RequestNo).ShouldBeFalse();
        }
        reply.RequestBody.ShouldBeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShouqianbaPaymentNotificationsRequireOriginalSignedBytesAndMatchingPaidOrder(bool closed)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba }, NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkPaying("order");
        if (closed) payment.MarkClosed();
        await work.SaveChanges();

        using var key = RSA.Create(2048);
        var options = new PaymentsModuleOptions { ApiDomain = "https://local.invalid" };
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ShouqianbaPublicKey"] = key.ExportSubjectPublicKeyInfoPem(),
        }).Build().Bind(options);
        using var http = new HttpClient(new LocalReply("{}"));
        var provider = ActivatorUtilities.CreateInstance<ShouqianbaPaymentProvider>(scope.ServiceProvider, new ShouqianbaApiClient(http, options));
        Task<PaymentCallbackResult> Notify(string? amount = "1000", string order = "PAID", string status = "SUCCESS",
            string? trade = "trade", string? terminal = null, bool tamper = false, string? clientSn = null, string sn = "order")
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(new
            {
                client_sn = clientSn ?? payment.ClientSn, terminal_sn = terminal, sn, order_status = order,
                status, total_amount = amount, trade_no = trade
            }, new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
            var request = new DefaultHttpContext().Request;
            request.Headers.Authorization = Convert.ToBase64String(key.SignData(body, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            request.Body = new MemoryStream(tamper ? [.. body, (byte)' '] : body);
            return provider.HandlePaymentNotifyAsync(request);
        }

        var otherProvider = new Payment(Charge() with { Provider = PaymentProviderEnum.Virtual }, NextNo(), new PaymentsModuleOptions(), work);
        await work.SaveChanges();
        (await Notify(clientSn: otherProvider.ClientSn)).Success.ShouldBeFalse();
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(null))
            (await Notify()).Success.ShouldBeFalse();
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(NextNo()))
            (await Notify()).Success.ShouldBeFalse();
        (await Notify(sn: "unrelated")).Success.ShouldBeFalse();
        (await Notify(tamper: true)).Success.ShouldBeFalse();
        (await Notify(amount: null)).Success.ShouldBeFalse();
        (await Notify(amount: "999")).Success.ShouldBeFalse();
        (await Notify(trade: null)).Success.ShouldBeFalse();
        (await Notify(order: "REFUNDED")).Success.ShouldBeFalse();
        (await Notify(status: "FAIL_CANCELED")).Success.ShouldBeFalse();
        (await Notify(terminal: "another")).Success.ShouldBeFalse();
        (await Read(payment.ClientSn, tenant)).Status.ShouldBe(closed ? PaymentStatusEnum.Closed : PaymentStatusEnum.Paying);

        var accepted = await Notify();
        accepted.Success.ShouldBeTrue();
        accepted.ResponseBody.ShouldBe("success");
        (await Notify(terminal: "local")).Success.ShouldBeTrue();
        (await Notify(trade: "conflicting")).Success.ShouldBeFalse();
        (await provider.HandleRefundNotifyAsync(new DefaultHttpContext().Request)).Success.ShouldBeFalse();
        var saved = await Read(payment.ClientSn, tenant);
        saved.Status.ShouldBe(closed ? PaymentStatusEnum.ReviewRequired : PaymentStatusEnum.Succeeded);
        saved.TransactionId.ShouldBe("trade");
        saved.PaidAt.HasValue.ShouldBe(!closed);
    }

    [Fact]
    public async Task ShouqianbaUncertainPaymentRemainsOpenAndCancelCanConfirmAnAbort()
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba }, NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkPaying("order");
        await work.SaveChanges();

        using var query = new HttpClient(new LocalReply(JsonSerializer.Serialize(new
        {
            result_code = "200", biz_response = new
            {
                result_code = "SUCCESS", data = new { client_sn = payment.ClientSn, order_status = "PAY_ERROR", status = "FAIL_IO_1" }
            }
        })));
        await ShouqianbaHandler(scope, query).Handle(new SyncPaymentRequest(payment.ClientSn), default);
        await work.SaveChanges();
        (await Read(payment.ClientSn, tenant)).Status.ShouldBe(PaymentStatusEnum.Paying);

        using var cancel = new HttpClient(new LocalReply("""{"result_code":"200","biz_response":{"result_code":"CANCEL_ABORT_SUCCESS"}}"""));
        await ShouqianbaHandler(scope, cancel).Handle(new ClosePaymentRequest(payment.ClientSn, payment.Revision), default);
        await work.SaveChanges();
        (await Read(payment.ClientSn, tenant)).Status.ShouldBe(PaymentStatusEnum.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpiryChecksTheMockTransactionBeforeClosingOrFulfilling(bool paid)
    {
        using var scope = ScopedService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var sn = NextNo();
        var charge = new Payment(Charge(), sn, new PaymentsModuleOptions { PaymentExpireMinutes = 0 }, work);
        charge.MarkPaying("mock");
        var transaction = work.Attach(new MockPaymentTransaction(Guid.NewGuid().ToString("N"), sn, "https://local.invalid",
            charge.Amount, charge.Currency, charge.Subject, charge.Provider, charge.Channel,
            DateTimeOffset.UtcNow.AddMinutes(paid ? 1 : -1)));
        if (paid) transaction.ConfirmSucceeded("paid");
        await work.SaveChanges();

        var sender = new MockPaymentProvider(new Channel(), work, new PaymentHttpContext());
        var result = await sender.QueryPaymentAsync(charge);
        result.Status.ShouldBe(paid ? PaymentStatusEnum.Succeeded : PaymentStatusEnum.Closed);
        await work.SaveChanges();
        using var check = ScopedService.CreateScope();
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<MockPaymentTransaction>()
            .Single(x => x.ClientSn == sn).ToPaymentStatus().ShouldBe(result.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MockChannelReceiptSurvivesCallerRollbackWithoutCommittingUnrelatedChanges(bool refund)
    {
        var request = Charge();
        var unrelated = NextNo();
        var refundNo = NextNo();
        var clientSn = refund ? await Paid() : string.Empty;
        string? url = null;
        using (var scope = ScopedService.CreateScope())
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            _ = new Payment(Charge(), unrelated, new PaymentsModuleOptions(), work);
            var mock = new MockPaymentProvider(new Channel(), work, new PaymentHttpContext());
            var handler = ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider, (IEnumerable<IPaymentProvider>)[mock]);
            if (refund)
            {
                var attempt = new CreatePaymentRefundRequest { ClientSn = clientSn, Revision = (await Read(clientSn)).Revision, RefundRequestNo = refundNo, Amount = 2m };
                (await handler.Handle(attempt, default)).Status.ShouldBe(PaymentRefundStatusEnum.Succeeded);
            }
            else
            {
                var created = await handler.Handle(request, default);
                clientSn = created.Payment.ClientSn;
                url = created.Prepay.CodeUrl.ShouldNotBeNull();
            }
            // 调用方放弃本次工作单元. 交易凭证应和已登记的渠道结果一起保留.
        }

        using var check = ScopedService.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        reader.Query<Payment>().Any(x => x.ClientSn == unrelated).ShouldBeFalse();
        if (refund)
        {
            (await Read(clientSn)).RefundedAmount.ShouldBe(2m);
            reader.Query<MockPaymentRefund>().Single(x => x.RefundRequestNo == refundNo).Status.ShouldBe(PaymentRefundStatusEnum.Succeeded);
        }
        else
        {
            (await Start(request, new Channel())).Prepay.CodeUrl.ShouldBe(url);
            var transaction = reader.Query<MockPaymentTransaction>().Single(x => x.ClientSn == clientSn);
            url.ShouldBe($"https://local.invalid/mocking/payments/{transaction.Token}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShouqianbaCloseAndRevokeUseTheSignedCancelOperation(bool revoke)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba }, NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkPaying("order");
        await work.SaveChanges();
        var reply = new LocalReply("""{"result_code":"200","biz_response":{"result_code":"CANCEL_ABORT_SUCCESS"}}""");
        using var http = new HttpClient(reply);
        var handler = ShouqianbaHandler(scope, http);
        if (revoke) await handler.Handle(new RevokePaymentRequest(payment.ClientSn, payment.Revision), default);
        else await handler.Handle(new ClosePaymentRequest(payment.ClientSn, payment.Revision), default);
        await work.SaveChanges();

        reply.RequestUri!.AbsolutePath.ShouldBe("/upay/v2/cancel");
        var signature = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(reply.RawBody + "test-only")));
        reply.Authorization.ShouldBe($"local {signature}");
        (await Read(payment.ClientSn, tenant)).Status.ShouldBe(revoke ? PaymentStatusEnum.Revoked : PaymentStatusEnum.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShouqianbaRequiresOperatorAndChannelInputsBeforeCreatingPayment(bool pay)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant, setPayway: false);
        await work.SaveChanges();
        var request = Charge() with
        {
            Provider = PaymentProviderEnum.Shouqianba,
            Channel = pay ? PaymentChannelEnum.Pay : PaymentChannelEnum.Precreate
        };
        var reply = new LocalReply("""{"result_code":"200","biz_response":{"result_code":"PRECREATE_SUCCESS","data":{"sn":"order"}}}""");
        using var http = new HttpClient(reply);
        var handler = ShouqianbaHandler(scope, http);
        var error = await Record.ExceptionAsync(() => handler.Handle(request, default));
        using var check = ScopedService.CreateScope();
        using var current = check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Payment>()
            .Any(x => x.RequestNo == request.RequestNo).ShouldBeFalse();
        error.ShouldBeOfType<BusinessException>();
        reply.RequestBody.ShouldBeNull();
    }

    [Theory]
    [InlineData("FAIL_CANCELED", "PARTIAL_REFUNDED", "1000")]
    [InlineData("SUCCESS", "PAID", "1000")]
    [InlineData("SUCCESS", "PARTIAL_REFUNDED", "900")]
    public async Task ShouqianbaConflictingRefundAcknowledgementDoesNotSettle(string status, string order, string total)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba }, NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkSucceeded("trade");
        await work.SaveChanges();
        var request = new CreatePaymentRefundRequest { ClientSn = payment.ClientSn, Revision = payment.Revision, RefundRequestNo = NextNo(), Amount = 2m };
        var reply = new LocalReply(JsonSerializer.Serialize(new
        {
            result_code = "200", biz_response = new
            {
                result_code = "REFUND_SUCCESS", data = new
                {
                    client_sn = payment.ClientSn, sn = "order", trade_no = "trade", status, order_status = order,
                    total_amount = total, settlement_amount = "200"
                }
            }
        }));
        using var http = new HttpClient(reply);
        (await ShouqianbaHandler(scope, http).Handle(request, default)).Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        var saved = await Read(payment.ClientSn, tenant);
        saved.RefundedAmount.ShouldBe(0m);
        saved.ReservedRefundAmount.ShouldBe(2m);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShouqianbaUsesTenantPaymentInputsAndAppliesOnlyConfirmedPayment(bool pay)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        await work.SaveChanges();
        var request = Charge() with
        {
            Provider = PaymentProviderEnum.Shouqianba,
            Channel = pay ? PaymentChannelEnum.Pay : PaymentChannelEnum.Precreate,
            AuthCode = pay ? "000123456789" : null
        };
        var reply = new LocalReply(pay
            ? """{"result_code":"200","biz_response":{"result_code":"PAY_SUCCESS","data":{"sn":"order","client_sn":"$clientSn$","status":"SUCCESS","order_status":"PAID","total_amount":"1000","trade_no":"trade"}}}"""
            : """{"result_code":"200","biz_response":{"result_code":"PRECREATE_SUCCESS","data":{"sn":"order","client_sn":"$clientSn$","status":"CREATED","order_status":"CREATED","total_amount":"1000","qr_code":"local:qr"}}}""");
        using var http = new HttpClient(reply);
        var result = await ShouqianbaHandler(scope, http).Handle(request, default);
        await work.SaveChanges();
        var saved = await Read(result.Payment.ClientSn, tenant);
        saved.Status.ShouldBe(pay ? PaymentStatusEnum.Succeeded : PaymentStatusEnum.Paying);
        reply.RequestUri!.AbsolutePath.ShouldBe(pay ? "/upay/v2/pay" : "/upay/v2/precreate");
        var body = reply.RequestBody!.AsObject();
        (body["operator"]?.GetValue<string>()).ShouldBe("cashier");
        body["notify_url"]!.GetValue<string>().ShouldContain("__tenant=" + tenant);
        if (pay)
        {
            body.ContainsKey("payway").ShouldBeFalse();
            body["dynamic_id"]!.GetValue<string>().ShouldBe(request.AuthCode);
            saved.TransactionId.ShouldBe("trade");
        }
        else
        {
            body["payway"]!.GetValue<string>().ShouldBe("2");
            body.ContainsKey("dynamic_id").ShouldBeFalse();
            result.Prepay.CodeUrl.ShouldBe("local:qr");
        }
    }

    [Fact]
    public async Task MissingTenantOperatorDoesNotRegisterAPayment()
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant, setOperator: false);
        await work.SaveChanges();
        var request = Charge() with { Provider = PaymentProviderEnum.Shouqianba };
        var reply = new LocalReply("{}");
        using var http = new HttpClient(reply);
        var error = await Should.ThrowAsync<BusinessException>(() => ShouqianbaHandler(scope, http).Handle(request, default));
        error.Message.ShouldContain("PaymentsOperator");
        reply.RequestBody.ShouldBeNull();
        using var check = ScopedService.CreateScope();
        using var current = check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Payment>().Any(x => x.RequestNo == request.RequestNo).ShouldBeFalse();
    }

    [Theory]
    [InlineData("PAY_FAIL")]
    [InlineData("PRECREATE_FAIL")]
    public async Task ConfirmedChannelRejectionClosesTheAttemptForReplay(string resultCode)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        await work.SaveChanges();
        var request = Charge() with
        {
            Provider = PaymentProviderEnum.Shouqianba,
            Channel = resultCode == "PAY_FAIL" ? PaymentChannelEnum.Pay : PaymentChannelEnum.Precreate,
            AuthCode = resultCode == "PAY_FAIL" ? "0012345" : null
        };
        var reply = new LocalReply(JsonSerializer.Serialize(new { result_code = "200", biz_response = new { result_code = resultCode } }));
        using var http = new HttpClient(reply);
        var handler = ShouqianbaHandler(scope, http);
        var rejected = await handler.Handle(request, default);
        rejected.Payment.Status.ShouldBe(PaymentStatusEnum.Failed);
        rejected.Payment.RequestNo.ShouldBe(request.RequestNo);
        using var check = ScopedService.CreateScope();
        using var current = check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var stored = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Payment>().Single(x => x.RequestNo == request.RequestNo);
        stored.Status.ShouldBe(PaymentStatusEnum.Failed);
        stored.PaidAt.ShouldBeNull();
        var replay = await handler.Handle(request, default);
        replay.Payment.ClientSn.ShouldBe(stored.ClientSn);
        replay.Payment.Status.ShouldBe(PaymentStatusEnum.Failed);
    }

    [Fact]
    public async Task RefundFailureForAnotherTransactionDoesNotReleaseThisReservation()
    {
        var (clientSn, refund) = await RequestShouqianbaRefund(
            """{"result_code":"REFUND_IN_PROGRESS"}""", "FAIL_CANCELED", "PAID", "700", "unrelated");
        refund.Status.ShouldBe(PaymentRefundStatusEnum.Processing);
        (await Read(clientSn, refund.TenantCode)).ReservedRefundAmount.ShouldBe(7m);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not a public key")]
    public async Task MissingOrInvalidNotificationKeyIsRejectedBeforeRegistration(string? key)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        await work.SaveChanges();
        var reply = new LocalReply("{}");
        using var http = new HttpClient(reply);
        var api = new ShouqianbaApiClient(http, new PaymentsModuleOptions { ShouqianbaPublicKey = key, ApiDomain = "https://local.invalid" });
        var provider = ActivatorUtilities.CreateInstance<ShouqianbaPaymentProvider>(scope.ServiceProvider, api);
        var handler = ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider, (IEnumerable<IPaymentProvider>)[provider]);
        var request = Charge() with { Provider = PaymentProviderEnum.Shouqianba };
        var error = await Should.ThrowAsync<BusinessException>(() => handler.Handle(request, default));
        error.Message.ShouldContain("ShouqianbaPublicKey");
        reply.RequestBody.ShouldBeNull();
        using var check = ScopedService.CreateScope();
        using var current = check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<Payment>().Any(x => x.RequestNo == request.RequestNo).ShouldBeFalse();
    }

    [Fact]
    public async Task MissingRefundOperatorAllowsCorrectedRetryAndReplayWithoutCredentials()
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant, setOperator: false);
        var payment = new Payment(Charge() with { Provider = PaymentProviderEnum.Shouqianba }, NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkSucceeded("trade");
        await work.SaveChanges();
        var request = new CreatePaymentRefundRequest { ClientSn = payment.ClientSn, Revision = payment.Revision, RefundRequestNo = NextNo(), Amount = 3m };
        var reply = new LocalReply("""{"result_code":"200","biz_response":{"result_code":"REFUND_IN_PROGRESS"}}""");
        using var http = new HttpClient(reply);
        var handler = ShouqianbaHandler(scope, http);
        await Should.ThrowAsync<BusinessException>(() => handler.Handle(request, default));
        reply.RequestBody.ShouldBeNull();
        (await Read(payment.ClientSn, tenant)).ReservedRefundAmount.ShouldBe(0m);

        var settings = work.ServiceProvider.GetRequiredService<ISettingService>();
        await settings.SetAsync(PaymentsSettings.Operator, SettingScopeEnumeration.Tenant, tenant, "refund-cashier");
        await work.SaveChanges();
        var reserved = await handler.Handle(request, default);
        reply.RequestBody!["operator"]!.GetValue<string>().ShouldBe("refund-cashier");
        reply.RequestBody!.AsObject().ContainsKey("notify_url").ShouldBeFalse();
        await settings.SetAsync(PaymentsSettings.TerminalKey, SettingScopeEnumeration.Tenant, tenant, null);
        await work.SaveChanges();
        (await handler.Handle(request, default)).Id.ShouldBe(reserved.Id);
        (await Read(payment.ClientSn, tenant)).ReservedRefundAmount.ShouldBe(3m);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChannelUsesTheValidatedSettingsForOneSubmissionAndReadsCurrentSettingsForQuery(bool refund)
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var request = Charge() with { Provider = PaymentProviderEnum.Shouqianba };
        var payment = new Payment(request, NextNo(), new PaymentsModuleOptions(), refund ? work : null);
        if (refund) payment.MarkSucceeded("trade");
        await work.SaveChanges();
        var settings = DispatchProxy.Create<ISettingService, RotatedTerminal>();
        ((RotatedTerminal)settings).First = await scope.ServiceProvider.GetRequiredService<ISettingService>().GetTenantSettings();
        var reply = new LocalReply(refund
            ? """{"result_code":"200","biz_response":{"result_code":"REFUND_IN_PROGRESS"}}"""
            : """{"result_code":"200","biz_response":{"result_code":"PRECREATE_SUCCESS","data":{"client_sn":"$clientSn$","total_amount":"1000","sn":"order"}}}""");
        using var http = new HttpClient(reply);
        using var key = RSA.Create(2048);
        var api = new ShouqianbaApiClient(http, new PaymentsModuleOptions
        {
            ApiDomain = "https://local.invalid", ShouqianbaPublicKey = key.ExportSubjectPublicKeyInfoPem()
        });
        var provider = new ShouqianbaPaymentProvider(api, new ShouqianbaCredentialsProvider(settings), work);
        var handler = ActivatorUtilities.CreateInstance<PaymentHandler>(scope.ServiceProvider, (IEnumerable<IPaymentProvider>)[provider]);
        if (refund)
        {
            var attempt = new CreatePaymentRefundRequest { ClientSn = payment.ClientSn, Revision = payment.Revision, RefundRequestNo = NextNo(), Amount = 1m };
            var reserved = await handler.Handle(attempt, default);
            (await handler.Handle(attempt, default)).Id.ShouldBe(reserved.Id);
            await Should.ThrowAsync<BusinessException>(() => handler.Handle(new SyncPaymentRefundRequest(attempt.RefundRequestNo), default));
        }
        else
        {
            var created = await handler.Handle(request, default);
            (await handler.Handle(request, default)).Payment.Id.ShouldBe(created.Payment.Id);
            await Should.ThrowAsync<BusinessException>(() => handler.Handle(new SyncPaymentRequest(created.Payment.ClientSn), default));
        }
        ((RotatedTerminal)settings).Reads.ShouldBe(2);
        reply.RequestBody!["terminal_sn"]!.GetValue<string>().ShouldBe("local");
    }

    public class RotatedTerminal : DispatchProxy
    {
        public List<ISetting> First { get; set; } = [];
        public int Reads { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => method?.Name == nameof(ISettingService.GetTenantSettings)
                ? Task.FromResult(++Reads == 1 ? First : new List<ISetting>())
                : throw new NotSupportedException(method?.Name);
    }

    [Fact]
    public async Task VirtualCallbacksDoNotChangeRealChannelTransactions()
    {
        using var scope = ScopedService.CreateScope();
        var tenant = NextNo();
        using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await ConfigureShouqianba(work, tenant);
        var request = Charge() with { Provider = PaymentProviderEnum.Shouqianba };
        var payment = new Payment(request, NextNo(), new PaymentsModuleOptions(), work);
        payment.MarkSucceeded("trade");
        var open = new Payment(request with { RequestNo = NextNo() }, NextNo(), new PaymentsModuleOptions(), work);
        open.MarkPaying("order");
        await work.SaveChanges();
        var attempt = new CreatePaymentRefundRequest { ClientSn = payment.ClientSn, Revision = payment.Revision, RefundRequestNo = NextNo(), Amount = 1m };
        using var http = new HttpClient(new LocalReply("""{"result_code":"200","biz_response":{"result_code":"REFUND_IN_PROGRESS"}}"""));
        await ShouqianbaHandler(scope, http).Handle(attempt, default);
        using var client = AnonymousClient;
        using var paymentResponse = await client.PostAsJsonAsync($"/payments/notify/shouqianba?__tenant={tenant}", new { open.ClientSn });
        paymentResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Read(open.ClientSn, tenant)).Status.ShouldBe(PaymentStatusEnum.Paying);
        using var refundResponse = await client.PostAsJsonAsync($"/payments/notify/shouqianba/refund?__tenant={tenant}",
            new { payment.ClientSn, attempt.RefundRequestNo, status = "Succeeded" });
        refundResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Read(payment.ClientSn, tenant)).ReservedRefundAmount.ShouldBe(1m);
    }

    private sealed class PaymentHttpContext : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = new DefaultHttpContext
        {
            Request = { Scheme = "https", Host = new HostString("local.invalid") }
        };
    }
}
