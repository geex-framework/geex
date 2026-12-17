using System.Net;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Entities;
using Geex.Extensions.Payments.Core.Providers.Shouqianba;
using Geex.Extensions.Payments.Requests;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace Geex.Tests.FeatureTests;

public partial class PaymentsLifecycleTests
{
    [Fact]
    public async Task RefundLimitAppliesOnlyToNewAttemptsAndLegacyNumbersStillReplay()
    {
        var clientSn = await Paid();
        var channel = new Channel();
        var request = new CreatePaymentRefundRequest { ClientSn = clientSn, RefundRequestNo = NextNo(), Amount = 1m };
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

    private sealed class LocalReply(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
