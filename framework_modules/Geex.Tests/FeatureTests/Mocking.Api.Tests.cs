using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class MockingDisabledTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Fact]
    public async Task DefaultHostDoesNotPublishMockChannels()
    {
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        Assert.DoesNotContain(executor.Schema.QueryType.Fields, field => field.Name is "mockingCapabilities" or "mockSmsMessages");
        Assert.DoesNotContain(executor.Schema.MutationType!.Fields, field => field.Name is "createMockRule" or "confirmMockPaymentTransaction");
        await TestExtensions.WriteBusinessEvidence(nameof(DefaultHostDoesNotPublishMockChannels), new
        {
            queries = executor.Schema.QueryType.Fields.Select(field => field.Name).Where(name => name.StartsWith("mock")),
            mutations = executor.Schema.MutationType.Fields.Select(field => field.Name).Where(name => name.Contains("Mock"))
        });
    }
}

public sealed partial class MockingApiTests(ExtensionTestApplicationFactory factory) : ExtensionTestsBase(factory)
{
    [Fact]
    public async Task LoginScreenCanDiscoverEnabledChannelsBeforeSignIn()
    {
        using var client = AnonymousClient;
        var capabilities = await Execute(client, """
            query { mockingCapabilities { enabled management sms wechatWeb payments } }
            """);
        foreach (var channel in new[] { "enabled", "management", "sms", "wechatWeb", "payments" })
            Assert.True(capabilities[channel]!.GetValue<bool>(), channel);
        await TestExtensions.WriteBusinessEvidence(nameof(LoginScreenCanDiscoverEnabledChannelsBeforeSignIn),
            new { anonymous = capabilities });
    }

    private const string Send = """
        mutation($phone: ChinesePhoneNumber!) {
          generateCaptcha(request: { captchaProvider: Sms, purpose: Register, smsCaptchaPhoneNumber: $phone }) { key }
        }
        """;
    private const string Inbox = """
        query($phone: String!) {
          mockSmsMessages(phoneNumber: $phone) { id phoneNumber success errorMessage captchaCandidate }
        }
        """;

    [Fact]
    public async Task CapturedCodeRegistersAUserWhoCannotReadOrDeleteTheSmsInbox()
    {
        const string delete = "mutation($ids: [String!]!) { deleteMockSmsMessages(ids: $ids) }";
        var phone = "139" + Random.Shared.Next(10000000, 100000000);
        var control = "138" + Random.Shared.Next(10000000, 100000000);
        using var visitor = AnonymousClient;
        using var admin = SuperAdminClient;
        var challenge = await Execute(visitor, Send, new { phone });
        await Execute(visitor, Send, new { phone = control });
        var receipt = Assert.Single((await Execute(admin, Inbox, new { phone })).AsArray())!;
        Assert.True(receipt["success"]!.GetValue<bool>());
        Assert.Equal(phone, (string?)receipt["phoneNumber"]);
        var id = receipt["id"]!.GetValue<string>();
        var session = await Execute(visitor, """
            mutation($request: RegisterUserRequest!) { register(request: $request) { token userId } }
            """, new
        {
            request = new
            {
                username = "sms_" + ObjectId.GenerateNewId(), phoneNumber = phone, password = "Password123!".ToMd5(),
                captchaKey = challenge["key"]!.GetValue<string>(), captchaCode = receipt["captchaCandidate"]!.GetValue<string>()
            }
        });
        using var member = AnonymousClient;
        member.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Local", session["token"]!.GetValue<string>());
        var current = await Execute(member, "query { currentUser { id phoneNumber } }");
        Assert.Equal((string?)session["userId"], (string?)current["id"]);
        Assert.Equal(phone, (string?)current["phoneNumber"]);
        var selected = new { ids = new[] { id } };
        var deniedRead = await Reject(member, Inbox, new { phone }, "mockSmsMessages", "AUTH_NOT_AUTHORIZED");
        var deniedDelete = await Reject(member, delete, selected, "deleteMockSmsMessages", "AUTH_NOT_AUTHORIZED");
        var mixed = await Reject(admin, delete, new { ids = new[] { id, ObjectId.GenerateNewId().ToString() } },
            "deleteMockSmsMessages", "VALIDATION_ERROR");
        Assert.Equal(id, (string?)Assert.Single((await Execute(admin, Inbox, new { phone })).AsArray())!["id"]);

        Assert.True((await Execute(admin, delete, selected)).GetValue<bool>());
        var remaining = (await Execute(admin, Inbox, new { phone })).AsArray();
        Assert.Empty(remaining);
        var retained = Assert.Single((await Execute(admin, Inbox, new { phone = control })).AsArray())!;
        await TestExtensions.WriteBusinessEvidence(nameof(CapturedCodeRegistersAUserWhoCannotReadOrDeleteTheSmsInbox),
            new
            {
                registered = session["userId"], signedIn = current["id"], receiptId = id,
                read = deniedRead["extensions"]!["code"], delete = deniedDelete["extensions"]!["code"],
                mixedDelete = mixed["extensions"]!["code"], remaining = remaining.Count, retainedId = retained["id"]
            });
    }

    [Fact]
    public async Task FailedSmsSurvivesRollbackAndDisablingTheRuleAllowsAnImmediateRetry()
    {
        var phone = "137" + Random.Shared.Next(10000000, 100000000);
        const string failure = "模拟渠道暂时不可用.";
        using var admin = SuperAdminClient;
        using var visitor = AnonymousClient;
        var created = await Execute(admin, """
            mutation($request: CreateMockRuleRequest!) { createMockRule(request: $request) { id } }
            """, new { request = new { name = "sms_" + phone, target = "SmsSender", operation = "SendAsync",
                match = new { phoneNumber = phone }, outcome = "Throw", response = failure } });
        var id = created["id"]!.GetValue<string>();
        var reviewed = await ReadRule();
        Assert.True(reviewed["enabled"]!.GetValue<bool>());
        await Reject(visitor, Send, new { phone }, "generateCaptcha", "VALIDATION_ERROR");
        var failed = Assert.Single((await Execute(admin, Inbox, new { phone })).AsArray())!;
        Assert.False(failed["success"]!.GetValue<bool>());
        Assert.Equal(failure, (string?)failed["errorMessage"]);

        var revision = reviewed["revision"]!.GetValue<string>();
        const string toggle = """
            mutation($request: SetMockRuleEnabledRequest!) { setMockRuleEnabled(request: $request) { enabled } }
            """;
        await Execute(admin, toggle, new { request = new { id, revision, enabled = false } });
        var conflict = await Reject(admin, toggle, new { request = new { id, revision, enabled = true } },
            "setMockRuleEnabled", "Conflict");
        Assert.Equal("RevisionChanged", (string?)conflict["extensions"]!["reason"]);
        var disabled = await ReadRule();
        Assert.False(disabled["enabled"]!.GetValue<bool>());
        Assert.NotEqual(revision, (string?)disabled["revision"]);
        var retry = await Execute(visitor, Send, new { phone });
        Assert.NotEmpty(retry["key"]!.GetValue<string>());
        var receipts = (await Execute(admin, Inbox, new { phone })).AsArray();
        Assert.Equal(2, receipts.Count);
        Assert.Contains(receipts, row => (string?)row!["id"] == (string?)failed["id"]);
        Assert.Single(receipts, row => row!["success"]!.GetValue<bool>());
        await TestExtensions.WriteBusinessEvidence(nameof(FailedSmsSurvivesRollbackAndDisablingTheRuleAllowsAnImmediateRetry),
            new
            {
                reviewed, failure = failed["errorMessage"], conflict = conflict["extensions"]!["reason"], disabled,
                receipts = receipts.Select(row => new { id = row!["id"], success = row["success"] })
            });

        async Task<JsonNode> ReadRule() =>
            (await Execute(admin, "query { mockRules { id revision enabled } }")).AsArray()
                .Single(row => (string?)row!["id"] == id)!;
    }

    private static async Task<JsonNode> Execute(HttpClient client, string operation, object? variables = null)
    {
        var (result, _) = await client.PostGqlRequest(operation, variables);
        Assert.Null(result["errors"]);
        return Assert.Single(result["data"]!.AsObject()).Value!;
    }

    private static async Task<JsonNode> Reject(HttpClient client, string operation, object variables, string field, string code)
    {
        var (result, _) = await client.PostGqlRequest(operation, variables, ignoreError: true);
        var error = Assert.Single(result["errors"]!.AsArray())!;
        Assert.Equal(field, (string?)error["path"]![0]);
        Assert.Equal(code, (string?)error["extensions"]!["code"]);
        Assert.Null(result["data"]?[field]);
        return error;
    }
}
