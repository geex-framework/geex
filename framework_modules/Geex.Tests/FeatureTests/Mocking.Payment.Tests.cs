using Geex.Extensions.Mocking.Core.Entities;
using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests;

public sealed partial class MockingApiTests
{
    [Fact]
    public async Task ExpiredCheckoutIsClosedBeforeTheNextSyncAndCannotBeConfirmed()
    {
        using var admin = SuperAdminClient;
        var created = await Execute(admin, """
            mutation($request: CreatePaymentRequest!) {
              createPayment(request: $request) { prepay { codeUrl } }
            }
            """, new { request = new { requestNo = ObjectId.GenerateNewId().ToString(), amount = 1m,
                channel = "Precreate", subject = "已过期" } });
        var token = new Uri(created["prepay"]!["codeUrl"]!.GetValue<string>()).Segments.Last();
        var rows = DB.Collection<MockPaymentTransaction>();
        await rows.UpdateOneAsync(x => x.Token == token,
            Builders<MockPaymentTransaction>.Update.Set(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        using var visitor = AnonymousClient;
        var receipt = await Execute(visitor, "query($token: String!) { mockPaymentTransaction(token: $token) { status } }", new { token });
        Assert.Equal("Closed", (string?)receipt["status"]);
        await Reject(visitor, """
            mutation($request: ConfirmMockPaymentTransactionRequest!) { confirmMockPaymentTransaction(request: $request) { status } }
            """, new { request = new { token, status = "Succeeded" } }, "confirmMockPaymentTransaction", "VALIDATION_ERROR");
    }

    [Theory]
    [InlineData("Succeeded", "Failed")]
    [InlineData("Failed", "Succeeded")]
    public async Task CheckoutFinalResultIsStableAndReachesThePaymentAfterSync(string outcome, string replacement)
    {
        using var admin = SuperAdminClient;
        const decimal amount = 12.34m;
        var created = await Execute(admin, """
            mutation($request: CreatePaymentRequest!) {
              createPayment(request: $request) { payment { clientSn status } prepay { codeUrl } }
            }
            """, new { request = new { requestNo = ObjectId.GenerateNewId().ToString(), amount,
                channel = "Precreate", subject = "模拟收银" } });
        var sn = created["payment"]!["clientSn"]!.GetValue<string>();
        Assert.Equal("Paying", (string?)created["payment"]!["status"]);
        var checkout = new Uri(created["prepay"]!["codeUrl"]!.GetValue<string>());
        Assert.StartsWith("/mocking/payments/", checkout.AbsolutePath);
        var token = checkout.Segments.Last();
        using var visitor = AnonymousClient;
        const string receipt = """
            query($token: String!) { mockPaymentTransaction(token: $token) { clientSn status amount transactionId } }
            """;
        var before = await Execute(visitor, receipt, new { token });
        Assert.Equal(sn, (string?)before["clientSn"]);
        Assert.Equal(amount, before["amount"]!.GetValue<decimal>());
        Assert.Equal("Paying", (string?)before["status"]);

        const string confirm = """
            mutation($request: ConfirmMockPaymentTransactionRequest!) {
              confirmMockPaymentTransaction(request: $request) { status }
            }
            """;
        await Execute(visitor, confirm, new { request = new { token, status = outcome } });
        var rejected = await Reject(visitor, confirm, new { request = new { token, status = replacement } },
            "confirmMockPaymentTransaction", "VALIDATION_ERROR");
        var settled = await Execute(visitor, receipt, new { token });
        Assert.Equal(outcome, (string?)settled["status"]);
        if (outcome == "Succeeded") Assert.NotEmpty(settled["transactionId"]!.GetValue<string>());

        const string read = """
            query($sn: String!) { payment(clientSn: $sn) { clientSn status transactionId remainingRefundableAmount } }
            """;
        var pending = await Execute(admin, read, new { sn });
        Assert.Equal("Paying", (string?)pending["status"]);
        await Execute(admin, """
            mutation($sn: String!) { syncPayment(request: {clientSn: $sn}) { status } }
            """, new { sn });
        var saved = await Execute(admin, read, new { sn });
        Assert.Equal(sn, (string?)saved["clientSn"]);
        Assert.Equal(outcome, (string?)saved["status"]);
        Assert.Equal((string?)settled["transactionId"], (string?)saved["transactionId"]);
        Assert.Equal(outcome == "Succeeded" ? amount : 0m, saved["remainingRefundableAmount"]!.GetValue<decimal>());
        await TestExtensions.WriteBusinessEvidence(nameof(CheckoutFinalResultIsStableAndReachesThePaymentAfterSync),
            new { outcome, replacement, before, rejected = rejected["extensions"]!["code"], settled, pending, saved });
    }
}
