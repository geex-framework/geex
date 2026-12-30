using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Authorization;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Requests;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public class PaymentsApiTests : TestsBase
{
    public PaymentsApiTests(TestApplicationFactory factory) : base(factory)
    {
    }

    [Theory]
    [InlineData(false, 0, 0)]
    [InlineData(true, 0, 12)]
    [InlineData(true, 2, 10)]
    public async Task RefundableAmountFilterMatchesThePaymentBalance(bool paid, int refund, int expected)
    {
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var payment = (await work.Request(new CreatePaymentRequest
        {
            RequestNo = ObjectId.GenerateNewId().ToString(), Subject = "余额筛选", Amount = 12m
        })).Payment;
        await work.SaveChanges();
        var sn = payment.ClientSn;
        if (paid)
        {
            await work.Request(new CompletePaymentRequest(sn, "tx-" + sn));
            await work.SaveChanges();
        }
        if (refund > 0)
        {
            await work.Request(new CreatePaymentRefundRequest
            {
                ClientSn = sn, Revision = (await work.Request(new GetPaymentRequest(sn)))!.Revision,
                RefundRequestNo = ObjectId.GenerateNewId().ToString()[^20..], Amount = refund
            });
            await work.SaveChanges();
        }

        using var client = SuperAdminClient;
        var (response, text) = await client.PostGqlRequest("""
            query($sn: String!, $expected: Decimal!) {
              matches: payments(filter: { clientSn: { eq: $sn }, remainingRefundableAmount: { eq: $expected } }) {
                items { remainingRefundableAmount }
              }
              higher: payments(filter: { clientSn: { eq: $sn }, remainingRefundableAmount: { gt: $expected } }) {
                totalCount
              }
            }
            """, new { sn, expected });
        response["errors"].ShouldBeNull(text);
        var data = response["data"]!;
        data["matches"]!["items"]!.AsArray().Single()!["remainingRefundableAmount"]!.GetValue<decimal>()
            .ShouldBe(expected);
        data["higher"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
    }

    [Theory]
    [InlineData("IPayment")]
    [InlineData("Payment")]
    public async Task PaymentRevisionHasTheSameNonNullContractOnTheInterfaceAndObject(string name)
    {
        using var client = SuperAdminClient;
        var (result, _) = await client.PostGqlRequest("""
            query($name: String!) { __type(name: $name) { fields { name type { kind ofType { name } } } } }
            """, new { name });
        var type = result["data"]!["__type"]!["fields"]!.AsArray()
            .Single(x => x!["name"]!.GetValue<string>() == "revision")!["type"]!;
        type["kind"]!.GetValue<string>().ShouldBe("NON_NULL");
        type["ofType"]!["name"]!.GetValue<string>().ShouldBe("String");
    }

    [Theory]
    [InlineData("payments", "Payments_query_payments")]
    [InlineData("payment", "Payments_query_payments")]
    [InlineData("paymentRefunds", "Payments_query_payments")]
    [InlineData("paymentRefund", "Payments_query_payments")]
    [InlineData("createPayment", "Payments_admin_processPayments")]
    [InlineData("syncPayment", "Payments_admin_processPayments")]
    [InlineData("closePayment", "Payments_admin_processPayments")]
    [InlineData("revokePayment", "Payments_admin_processPayments")]
    [InlineData("createPaymentRefund", "Payments_admin_processRefunds")]
    [InlineData("syncPaymentRefund", "Payments_admin_processRefunds")]
    public async Task PaymentOperationsRequireOnlyTheirOwnGroup(string field, string permission)
    {
        var username = "payments_" + ObjectId.GenerateNewId();
        var refund = ObjectId.GenerateNewId().ToString()[^20..];
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var user = work.Create(new CreateUserRequest { Username = username, Password = "Local-test-1" });
        await work.SaveChanges();
        var payment = (await work.Request(new CreatePaymentRequest
        {
            RequestNo = ObjectId.GenerateNewId().ToString(), Subject = "权限测试", Amount = 12m
        })).Payment;
        await work.SaveChanges();
        var sn = payment.ClientSn;
        var revision = payment.Revision;
        string? refundId = null;
        if (field.Contains("Refund"))
        {
            await work.Request(new CompletePaymentRequest(sn, "tx-" + refund));
            await work.SaveChanges();
            revision = (await work.Request(new GetPaymentRequest(sn)))!.Revision;
            if (field != "createPaymentRefund")
            {
                refundId = (await work.Request(new CreatePaymentRefundRequest { ClientSn = sn, Revision = revision, RefundRequestNo = refund, Amount = 2m })).Id;
                await work.SaveChanges();
            }
        }

        var operation = field switch
        {
            "payments" or "paymentRefunds" => $"query {{ {field}(take: 1) {{ totalCount }} }}",
            "payment" => $"query {{ payment(clientSn: \"{sn}\") {{ clientSn }} }}",
            "paymentRefund" => $"query {{ paymentRefund(refundRequestNo: \"{refund}\") {{ refundRequestNo }} }}",
            "createPayment" => $$"""mutation { createPayment(request: { requestNo: "{{refund}}", subject: "授权支付", amount: 2, channel: Precreate }) { payment { id } } }""",
            "createPaymentRefund" => $$"""mutation { createPaymentRefund(request: { clientSn: "{{sn}}", revision: "{{revision}}", refundRequestNo: "{{refund}}", amount: 2 }) { id } }""",
            "syncPaymentRefund" => $$"""mutation { syncPaymentRefund(request: { refundRequestNo: "{{refund}}", expectedId: "{{refundId}}" }) { id } }""",
            "closePayment" or "revokePayment" => $$"""mutation { {{field}}(request: { clientSn: "{{sn}}", revision: "{{revision}}" }) { id } }""",
            _ => $$"""mutation { {{field}}(request: { clientSn: "{{sn}}" }) { id } }"""
        };
        using var member = UserClient(username);
        var enforcer = scope.ServiceProvider.GetRequiredService<IRbacEnforcer>();
        await SaveUserPermissions(user.Id, PaymentsPermission.ConfirmReview);
        var (denied, _) = await member.PostGqlRequest(operation, new { }, ignoreError: true);
        var error = Assert.Single(denied["errors"].ShouldNotBeNull().AsArray());
        (error?["extensions"]?["code"]?.GetValue<string>()).ShouldBe("AUTH_NOT_AUTHORIZED");
        (denied["data"]?[field]).ShouldBeNull();

        await SaveUserPermissions(user.Id, AppPermission.FromExistedValue(permission));
        var (granted, _) = await member.PostGqlRequest(operation);
        granted["data"]![field].ShouldNotBeNull();
        enforcer.Enforce(user.Id, PaymentsPermission.ConfirmReview).ShouldBeFalse();
    }

    [Fact]
    public async Task InvalidChargeReportsAnActionableValidationError()
    {
        using var client = SuperAdminClient;
        var (result, _) = await client.PostGqlRequest("""
            mutation {
                createPayment(request: {requestNo: "invalid", amount: 0, subject: "Sale"}) {
                    payment { id managedByOrder }
                }
            }
            """, ignoreError: true);
        var error = Assert.Single(result["errors"]!.AsArray())!;
        error["message"]!.GetValue<string>().ShouldContain("支付金额");
        error["extensions"]!["code"]!.GetValue<string>().ShouldBe("VALIDATION_ERROR");
    }

    [Fact]
    public async Task SyncMissingPaymentReturnsNotFound()
    {
        using var client = SuperAdminClient;
        var clientSn = ObjectId.GenerateNewId().ToString();
        var (result, _) = await client.PostGqlRequest("""
            mutation Sync($clientSn: String!) {
                syncPayment(request: {clientSn: $clientSn}) { clientSn }
            }
            """, new { clientSn }, ignoreError: true);
        var error = Assert.Single(result["errors"]!.AsArray())!;
        error["path"]![0]!.GetValue<string>().ShouldBe("syncPayment");
        (error["extensions"]?["code"]?.GetValue<string>()).ShouldBe(GeexExceptionType.NotFound.Value);
        error["message"]!.GetValue<string>().ShouldContain(clientSn);
    }

    [Fact]
    public async Task QueryPaymentsShouldWork()
    {
        var client = SuperAdminClient;
        var query = """
            query {
                payments(skip: 0, take: 10) {
                    items { id clientSn status amount subject }
                    pageInfo { hasPreviousPage hasNextPage }
                    totalCount
                }
            }
            """;

        var (responseData, _) = await client.PostGqlRequest(query);
        responseData["data"]["payments"]["totalCount"].GetValue<int>().ShouldBeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task CreatePaymentMutationShouldWork()
    {
        var client = SuperAdminClient;
        var mutation = """
            mutation($request: CreatePaymentRequest!) {
                createPayment(request: $request) {
                    payment { clientSn status amount subject }
                    prepay { outTradeNo codeUrl }
                }
            }
            """;

        var variables = new
        {
            request = new
            {
                requestNo = ObjectId.GenerateNewId().ToString(),
                amount = 12.34m,
                subject = $"api payment {ObjectId.GenerateNewId()}",
                channel = PaymentChannelEnum.Precreate.Name,
            },
        };

        var (responseData, responseString) = await client.PostGqlRequest(mutation, variables);
        responseString.ShouldNotContain("errors");
        var payment = responseData["data"]["createPayment"]["payment"];
        payment["status"].GetValue<string>().ShouldBe(PaymentStatusEnum.Paying.Name);
        payment["amount"].GetValue<decimal>().ShouldBe(12.34m);

        var saved = await ReadPayment(client, payment["clientSn"]!.GetValue<string>());
        saved["status"]!.GetValue<string>().ShouldBe(PaymentStatusEnum.Paying.Name);
        saved["amount"]!.GetValue<decimal>().ShouldBe(12.34m);
        saved["subject"]!.GetValue<string>().ShouldBe(variables.request.subject);
    }

    [Fact]
    public async Task ClosePaymentMutationShouldWork()
    {
        string clientSn;
        string revision;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                RequestNo = ObjectId.GenerateNewId().ToString(),
                Amount = 8m,
                Subject = "api close test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
            revision = result.Payment.Revision;
        }

        var client = SuperAdminClient;
        var mutation = """
            mutation($request: ClosePaymentRequest!) {
                closePayment(request: $request) { clientSn status }
            }
            """;

        var (responseData, responseString) = await client.PostGqlRequest(mutation, new { request = new { clientSn, revision } });
        responseString.ShouldNotContain("errors");
        responseData["data"]["closePayment"]["status"].GetValue<string>().ShouldBe(PaymentStatusEnum.Closed.Name);

        var saved = await ReadPayment(client, clientSn);
        saved["status"]!.GetValue<string>().ShouldBe(PaymentStatusEnum.Closed.Name);
        saved["amount"]!.GetValue<decimal>().ShouldBe(8m);
        saved["subject"]!.GetValue<string>().ShouldBe("api close test");
    }

    private static async Task<JsonNode> ReadPayment(HttpClient client, string clientSn)
    {
        var (read, body) = await client.PostGqlRequest(
            "query($sn: String!) { payment(clientSn: $sn) { clientSn status amount subject } }", new { sn = clientSn });
        read["errors"].ShouldBeNull(body);
        var saved = read["data"]!["payment"]!;
        saved["clientSn"]!.GetValue<string>().ShouldBe(clientSn);
        return saved;
    }

    [Fact]
    public async Task QueryPaymentRefundsShouldWork()
    {
        var client = SuperAdminClient;
        var query = """
            query {
                paymentRefunds(take: 10) {
                    items { refundRequestNo clientSn status amount }
                    totalCount
                }
            }
            """;
        var (responseData, responseString) = await client.PostGqlRequest(query);
        responseString.ShouldNotContain("errors");
        responseData["data"]["paymentRefunds"]["totalCount"].GetValue<int>().ShouldBeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task CreatePaymentRefundMutationShouldWork()
    {
        string clientSn;
        using (var scope = ScopedService.CreateScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var result = await uow.Request(new CreatePaymentRequest
            {
                RequestNo = ObjectId.GenerateNewId().ToString(),
                Amount = 20m,
                Subject = "api refund test",
                Channel = PaymentChannelEnum.Precreate,
            });
            clientSn = result.Payment.ClientSn;
            await uow.SaveChanges();
            await uow.Request(new CompletePaymentRequest(clientSn, "tx-api-refund"));
            await uow.SaveChanges();
        }

        var client = SuperAdminClient;
        var mutation = """
            mutation($request: CreatePaymentRefundRequest!) {
                createPaymentRefund(request: $request) { refundRequestNo clientSn amount status }
            }
            """;

        var (quote, _) = await client.PostGqlRequest("""
            query($sn:String!) { payment(clientSn:$sn) { revision remainingRefundableAmount } }
            """, new { sn = clientSn });
        var revision = quote["data"]!["payment"]!["revision"]!.GetValue<string>();
        revision.ShouldNotBeNullOrEmpty();
        var refundRequestNo = Guid.NewGuid().ToString("N")[..20];
        var (responseData, responseString) = await client.PostGqlRequest(mutation, new
        {
            request = new { clientSn, revision, refundRequestNo, amount = 5m },
        });
        responseString.ShouldNotContain("errors");
        responseData["data"]["createPaymentRefund"]["status"].GetValue<string>().ShouldBe(PaymentRefundStatusEnum.Succeeded.Name);
        responseData["data"]["createPaymentRefund"]["amount"].GetValue<decimal>().ShouldBe(5m);
        var second = new { clientSn, revision, refundRequestNo = Guid.NewGuid().ToString("N")[..20], amount = 2m };
        using var rejected = await client.PostAsJsonAsync(GqlEndpoint, new { query = mutation, variables = new { request = second } });
        rejected.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var error = await rejected.Content.ReadFromJsonAsync<JsonObject>();
        error!["errors"]![0]!["extensions"]!["code"]!.GetValue<string>().ShouldBe("Conflict");
        var (after, _) = await client.PostGqlRequest("""
            query($sn:String!) { payment(clientSn:$sn) { revision remainingRefundableAmount } }
            """, new { sn = clientSn });
        after["data"]!["payment"]!["remainingRefundableAmount"]!.GetValue<decimal>().ShouldBe(15m);
        after["data"]!["payment"]!["revision"]!.GetValue<string>().ShouldNotBe(revision);
        await TestExtensions.WriteBusinessEvidence(nameof(CreatePaymentRefundMutationShouldWork), new
        {
            endpoint = "/graphql", request = new { query = mutation, variables = new { request = new { clientSn, revision, refundRequestNo, amount = 5m } } },
            response = responseData
        });
    }
}
