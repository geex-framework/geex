using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Captcha.Abstractions;
using Geex.Extensions.Captcha.Abstractions.Requests;
using Geex.Extensions.Captcha.Core;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Sms;
using Geex.Extensions.Requests.Accounting;
using Geex.MultiTenant;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using StackExchange.Redis.Extensions.Core;
using StackExchange.Redis.Extensions.Core.Abstractions;

namespace Geex.Tests.FeatureTests;

internal sealed class TestSmsSender(ISmsSender inner) : ISmsSender
{
    private static readonly ConcurrentDictionary<string, Exception> Failures = new();

    public static void FailNextSend(string phone) => Failures[phone] = new IOException("Provider unavailable");

    public Task SendAsync(string phoneNumber, IReadOnlyList<string> templateParams, CancellationToken cancellationToken = default)
    {
        if (Failures.TryRemove(phoneNumber, out var error)) throw error;
        return inner.SendAsync(phoneNumber, templateParams, cancellationToken);
    }
}

[Collection(nameof(TestsCollection))]
public class CaptchaApiTests : TestsBase
{
    private const string GenerateSms = """
        mutation($request: SendCaptchaRequest!) {
            generateCaptcha(request: $request) { key captchaType imageBase64 }
        }
        """;

    public CaptchaApiTests(TestApplicationFactory factory) : base(factory)
    {
    }

    [Fact]
    public async Task SchemaRequiresPurposeAndRegistrationProofWithoutDefaults()
    {
        var executor = await RootService.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
        var schema = executor.Schema;
        var generation = schema.GetType<InputObjectType>(nameof(SendCaptchaRequest));
        var registration = schema.GetType<InputObjectType>(nameof(RegisterUserRequest));
        foreach (var field in new[] { generation.Fields["purpose"], generation.Fields["captchaProvider"],
            registration.Fields["phoneNumber"], registration.Fields["captchaKey"], registration.Fields["captchaCode"] })
        {
            field.Type.ShouldBeOfType<NonNullType>();
            field.DefaultValue.ShouldBeNull();
        }
        schema.GetType<ObjectType>("Mutation").Fields.Any(field => field.Name == "validateCaptcha").ShouldBeFalse();
        schema.GetType<ObjectType>("Captcha").Fields.Any(field => field.Name == "code").ShouldBeFalse();
    }

    [Fact]
    public async Task RequiredPasswordCaptchaCannotBeOmitted()
    {
        using var required = RequirePasswordCaptcha();
        var uow = ScopedService.GetRequiredService<IUnitOfWork>();
        var error = await Should.ThrowAsync<BusinessException>(async () =>
            await uow.Request(new AuthenticateRequest
            {
                UserIdentifier = GeexConstants.SuperAdminName,
                Password = GeexConstants.SuperAdminName.ToMd5(),
            }));
        error.Message.ShouldContain("验证码");
    }

    [Fact]
    public async Task PasswordLoginFailsClosedWhenTheHostRequiresCaptchaWithoutAVerifier()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var uow = new Geex.Storage.GeexDbContext(services);
        var handler = ActivatorUtilities.CreateInstance<Geex.Extensions.Authentication.Core.Handlers.AuthenticationHandler>(
            ScopedService, uow, new AuthenticationModuleOptions { RequirePasswordLoginCaptcha = true });
        var error = await Should.ThrowAsync<BusinessException>(() => handler.Handle(new AuthenticateRequest
        {
            UserIdentifier = GeexConstants.SuperAdminName,
            Password = GeexConstants.SuperAdminName.ToMd5(),
            CaptchaKey = "unknown",
            CaptchaCode = "invalid",
        }, CancellationToken.None));
        error.ExceptionName.ShouldBe(GeexExceptionType.ValidationFailed.Name);
        error.Message.ShouldContain("验证码服务未启用");
    }

    [Fact]
    public async Task RegistrationCannotOmitSmsCaptcha()
    {
        var uow = ScopedService.GetRequiredService<IUnitOfWork>();
        var error = await Should.ThrowAsync<BusinessException>(async () =>
            await uow.Request(new RegisterUserRequest
            {
                Username = "captcha_registration",
                PhoneNumber = "13900000101",
                Password = "Password123!".ToMd5(),
                CaptchaKey = null!,
                CaptchaCode = null!,
            }));
        error.Message.ShouldContain("验证码");
    }

    [Fact]
    public async Task ExternalRegistrationWithPhoneCannotOmitSmsCaptcha()
    {
        var uow = ScopedService.GetRequiredService<IUnitOfWork>();
        var resolve = await uow.Request(new ResolveLoginRequest
        {
            LoginProvider = TestLoginProviders.TestExternal,
            Code = TestLoginProvider.RegisterIdentity("external_phone_captcha"),
        });
        var request = new RegisterAndLinkLoginRequest
        {
            UserLoginLinkToken = resolve.UserLoginLinkToken!,
            Username = "external_phone_captcha",
            PhoneNumber = "13900000102",
            Password = "Password123!".ToMd5(),
        };
        var error = await Should.ThrowAsync<BusinessException>(() => uow.Request(request));
        error.Message.ShouldContain("验证码");

        using var client = AnonymousClient;
        var (key, code) = await SendSms(client, request.PhoneNumber, CaptchaPurpose.RegisterAndLinkLogin);
        const string register = """
            mutation($request: RegisterAndLinkLoginRequest!) {
                registerAndLinkLogin(request: $request) { userId token }
            }
            """;
        var payload = new
        {
            userLoginLinkToken = request.UserLoginLinkToken,
            username = request.Username,
            phoneNumber = request.PhoneNumber,
            password = request.Password,
            captchaKey = key,
            captchaCode = code,
        };
        var (wrong, _) = await client.PostGqlRequest(register, new { request = payload with { captchaCode = "invalid" } }, ignoreError: true);
        AssertCaptchaError(wrong);
        var (response, _) = await client.PostGqlRequest(register, new { request = payload });
        response["errors"].ShouldBeNull();
        var id = response["data"]!["registerAndLinkLogin"]!["userId"]!.GetValue<string>();
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        saved.Query<User>().Single(x => x.Id == id).PhoneNumber.ShouldBe(request.PhoneNumber);
        UserLogin.FindUser(saved, TestLoginProviders.TestExternal, "external_phone_captcha")!.Id.ShouldBe(id);
    }

    [Fact]
    public async Task SendingTwiceToSamePhoneShouldBeRejected()
    {
        var uow = ScopedService.GetRequiredService<IUnitOfWork>();
        const string phone = "13900000103";
        var request = new SendCaptchaRequest { CaptchaProvider = CaptchaProvider.Sms, Purpose = CaptchaPurpose.Register, SmsCaptchaPhoneNumber = phone };
        await uow.Request(request);
        var error = await Should.ThrowAsync<BusinessException>(async () => await uow.Request(request));
        error.Message.ShouldContain("60");
        var other = request with { Purpose = CaptchaPurpose.RegisterAndLinkLogin };
        await Should.ThrowAsync<BusinessException>(() => uow.Request(other));
        VirtualSmsStore.Sent.Count(x => x.Phone == phone).ShouldBe(1);

        using (ScopedService.GetRequiredService<ICurrentTenant>().Change("another_tenant"))
        {
            await uow.Request(other);
        }
        VirtualSmsStore.Sent.Count(x => x.Phone == phone).ShouldBe(2);
        var redis = ScopedService.GetRequiredService<IRedisDatabase>().Database;
        var cooldown = $"SmsCaptchaCooldown::{phone}";
        var ttl = await redis.KeyTimeToLiveAsync(cooldown);
        ttl!.Value.TotalSeconds.ShouldBeInRange(50, 60);
        await redis.KeyExpireAsync(cooldown, TimeSpan.Zero);
        await uow.Request(other);
        VirtualSmsStore.Sent.Count(x => x.Phone == phone).ShouldBe(3);
    }

    [Fact]
    public async Task FailedSmsSendReportsErrorAndAllowsImmediateRetry()
    {
        const string phone = "13900000104";
        using var client = AnonymousClient;
        TestSmsSender.FailNextSend(phone);
        var (failure, _) = await client.PostGqlRequest(GenerateSms,
            new { request = new { captchaProvider = "Sms", purpose = "Register", smsCaptchaPhoneNumber = phone } }, ignoreError: true);
        (failure["data"]?["generateCaptcha"]).ShouldBeNull();
        AssertCaptchaError(failure);
        failure["errors"]![0]!["message"]!.GetValue<string>().ShouldContain("发送失败");
        VirtualSmsStore.Sent.Any(x => x.Phone == phone).ShouldBeFalse();
        await SendSms(client, phone, CaptchaPurpose.Register);
    }

    [Theory]
    [InlineData("Image", "PasswordLogin", "", null)]
    [InlineData("Image", "Register", "a", null)]
    [InlineData("Sms", "PasswordLogin", null, "13900000109")]
    [InlineData("Sms", "Register", "a", "13900000109")]
    [InlineData("Sms", "RegisterAndLinkLogin", null, null)]
    public async Task GenerationRequiresTheCorrectProviderAndSubject(string provider, string purpose, string? user, string? phone)
    {
        using var client = AnonymousClient;
        var (result, _) = await client.PostGqlRequest(GenerateSms, new
        {
            request = new { captchaProvider = provider, purpose, userIdentifier = user, smsCaptchaPhoneNumber = phone },
        }, ignoreError: true);
        AssertCaptchaError(result);
        VirtualSmsStore.Sent.Any(x => x.Phone == "13900000109").ShouldBeFalse();
    }

    [Fact]
    public async Task ConcurrentRequestsAcrossPurposesCanOnlySendOneSms()
    {
        const string phone = "13900000110";
        async Task<JsonNode> Generate(string purpose)
        {
            using var client = AnonymousClient;
            var (response, _) = await client.PostGqlRequest(GenerateSms,
                new { request = new { captchaProvider = "Sms", purpose, smsCaptchaPhoneNumber = phone } }, ignoreError: true);
            return response;
        }
        var results = await Task.WhenAll(Generate("Register"), Generate("RegisterAndLinkLogin"));
        var success = results.Single(x => x["errors"] == null);
        success["data"]!["generateCaptcha"]!["key"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        AssertCaptchaError(results.Single(x => x["errors"] != null));
        VirtualSmsStore.Sent.Count(x => x.Phone == phone).ShouldBe(1);
    }

    [Fact]
    public async Task SmsCanOnlyBeConsumedOnceInItsOriginalTenantAndPurpose()
    {
        const string phone = "13900000105";
        using var client = AnonymousClient;
        var (key, code) = await SendSms(client, phone, CaptchaPurpose.Register);
        async Task<bool> Consume(string? tenant = null, CaptchaPurpose? purpose = null)
        {
            using var scope = RootService.CreateScope();
            using var context = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
            var verifier = scope.ServiceProvider.GetRequiredService<ICaptchaVerifier>();
            return await verifier.TryConsumeAsync(purpose ?? CaptchaPurpose.Register, phone, key, code, CancellationToken.None);
        }

        (await Consume("other_tenant")).ShouldBeFalse();
        (await Consume(purpose: CaptchaPurpose.RegisterAndLinkLogin)).ShouldBeFalse();
        (await Consume(purpose: CaptchaPurpose.PasswordLogin)).ShouldBeFalse();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Consume()));
        results.Count(x => x).ShouldBe(1);
        (await Consume()).ShouldBeFalse();
    }

    [Fact]
    public async Task SmsExpiresFiveMinutesAfterIssuance()
    {
        const string phone = "13900000106";
        using var client = AnonymousClient;
        var (key, code) = await SendSms(client, phone, CaptchaPurpose.Register);
        var redis = ScopedService.GetRequiredService<IRedisDatabase>().Database;
        var ttl = await redis.KeyTimeToLiveAsync($"SmsCaptcha:{key}");
        ttl!.Value.TotalSeconds.ShouldBeInRange(290, 300);
        await redis.KeyExpireAsync($"SmsCaptcha:{key}", TimeSpan.Zero);
        var verifier = ScopedService.GetRequiredService<ICaptchaVerifier>();
        (await verifier.TryConsumeAsync(CaptchaPurpose.Register, phone, key, code, CancellationToken.None)).ShouldBeFalse();
    }

    [Fact]
    public void ImageCaptchaShouldRenderBitmap()
    {
        var captcha = new ImageCaptcha();
        using var stream = captcha.Bitmap;
        stream.Length.ShouldBeGreaterThan(0);
        captcha.Code.Length.ShouldBe(5);
    }

    [Fact]
    public async Task GenerateImageCaptchaShouldWork()
    {
        using var required = RequirePasswordCaptcha();
        using var client = AnonymousClient;
        var mutation = """
            mutation {
                generateCaptcha(request: { captchaProvider: Image, purpose: PasswordLogin, userIdentifier: "superAdmin" }) {
                    key
                    captchaType
                    imageBase64
                }
            }
            """;
        var (responseData, responseString) = await client.PostGqlRequest(mutation);
        responseString.ShouldNotContain("errors");
        var captcha = responseData["data"]!["generateCaptcha"]!;
        var key = captcha["key"]!.GetValue<string>();
        var imageBase64 = captcha["imageBase64"]!.GetValue<string>();
        key.ShouldNotBeNullOrEmpty();
        imageBase64.ShouldNotBeNullOrEmpty();

        using var scope = RootService.CreateScope();
        var redis = scope.ServiceProvider.GetRequiredService<IRedisDatabase>();
        var cached = await redis.GetNamedAsync<ImageCaptcha>(key);
        cached.ShouldNotBeNull();
        cached!.Code.ShouldNotBeNullOrEmpty();
        cached.Code.Length.ShouldBe(5);
        cached.CaptchaType.ShouldBe(CaptchaType.NumberAndLetter);
        captcha["captchaType"]!.GetValue<string>().ShouldBe(nameof(CaptchaType.NumberAndLetter));

        using var expectedStream = cached.Bitmap;
        Convert.ToBase64String(expectedStream.ToArray()).ShouldBe(imageBase64);

        var login = """
            mutation($request: AuthenticateRequest!) {
                authenticate(request: $request) { userId token }
            }
            """;
        var request = new
        {
            userIdentifier = GeexConstants.SuperAdminName,
            password = GeexConstants.SuperAdminName.ToMd5(),
            captchaKey = key,
            captchaCode = cached.Code.ToLowerInvariant(),
        };
        var (wrongUser, _) = await client.PostGqlRequest(login, new { request = request with { userIdentifier = "other" } }, ignoreError: true);
        AssertCaptchaError(wrongUser);
        var (wrongCode, _) = await client.PostGqlRequest(login, new { request = request with { captchaCode = "invalid" } }, ignoreError: true);
        AssertCaptchaError(wrongCode);
        var (validResponse, _) = await client.PostGqlRequest(login, new { request });
        validResponse["errors"].ShouldBeNull();
        validResponse["data"]!["authenticate"]!["userId"]!.GetValue<string>().ShouldBe(GeexConstants.SuperAdminId);
        var (replay, _) = await client.PostGqlRequest(login, new { request }, ignoreError: true);
        AssertCaptchaError(replay);
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("missing", true)]
    [InlineData("disabled", false)]
    [InlineData("disabled", true)]
    [InlineData("valid", false)]
    [InlineData("valid", true)]
    [InlineData("host", false)]
    [InlineData("host", true)]
    public async Task RegistrationChecksItsTargetBeforeCreatingAnAccount(string scenario, bool link)
    {
        var code = scenario == "host" ? "" : $"reg_{Guid.NewGuid():N}";
        var phone = $"139{Random.Shared.Next(10000000, 100000000)}";
        var name = $"reg_{Guid.NewGuid():N}";
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        if (scenario is "valid" or "disabled")
        {
            work.Create(new CreateTenantRequest { Code = code, Name = name });
            await work.SaveChanges();
        }
        using var client = AnonymousClient;
        client.DefaultRequestHeaders.Add("__tenant", code);
        var (key, sms) = await SendSms(client, phone, link ? CaptchaPurpose.RegisterAndLinkLogin : CaptchaPurpose.Register);
        var request = new Dictionary<string, string>
        {
            ["username"] = name, ["phoneNumber"] = phone, ["password"] = "Registration-1!".ToMd5(),
            ["captchaKey"] = key, ["captchaCode"] = sms
        };
        if (link)
        {
            using var tenant = ScopedService.GetRequiredService<ICurrentTenant>().Change(code);
            var external = await work.Request(new ResolveLoginRequest
            {
                LoginProvider = TestLoginProviders.TestExternal,
                Code = TestLoginProvider.RegisterIdentity(name)
            });
            request["userLoginLinkToken"] = external.UserLoginLinkToken!;
        }
        if (scenario == "disabled")
        {
            work.Query<ITenant>().Single(t => t.Code == code).IsEnabled = false;
            await work.SaveChanges();
        }
        var operation = link
            ? "mutation($request: RegisterAndLinkLoginRequest!) { session: registerAndLinkLogin(request: $request) { userId } }"
            : "mutation($request: RegisterUserRequest!) { session: register(request: $request) { userId } }";
        var (result, _) = await client.PostGqlRequest(operation, new { request }, ignoreError: true);
        using var check = RootService.CreateScope();
        var read = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var selected = check.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(code);
        var user = read.Query<User>().SingleOrDefault(x => x.Username == name);
        if (scenario is "missing" or "disabled")
        {
            user.ShouldBeNull();
            ((string?)result["errors"]![0]!["message"]).ShouldContain("租户");
        }
        else
        {
            result["errors"].ShouldBeNull();
            user.ShouldNotBeNull();
            (user.TenantCode ?? "").ShouldBe(code);
            user.Id.ShouldBe((string?)result["data"]!["session"]!["userId"]);
        }
    }

    [Fact]
    public async Task RegistrationVerifiesPhoneAndCodeThenReturnsALocalSession()
    {
        using var required = RequirePasswordCaptcha();
        const string phone = "13900000107";
        using var client = AnonymousClient;
        var (key, code) = await SendSms(client, phone, CaptchaPurpose.Register);
        const string register = """
            mutation($request: RegisterUserRequest!) {
                register(request: $request) { token userId user { id username } }
            }
            """;
        var request = new
        {
            username = "registration_with_captcha",
            phoneNumber = phone,
            password = "Password123!".ToMd5(),
            captchaKey = key,
            captchaCode = code,
        };
        var (wrongPhone, _) = await client.PostGqlRequest(register, new { request = request with { phoneNumber = "13900000108" } }, ignoreError: true);
        AssertCaptchaError(wrongPhone);
        var (wrongCode, _) = await client.PostGqlRequest(register, new { request = request with { captchaCode = "invalid" } }, ignoreError: true);
        AssertCaptchaError(wrongCode);
        using (var check = RootService.CreateScope())
        {
            var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
            saved.Query<User>().Any(x => x.Username == request.username).ShouldBeFalse();
        }

        var (response, _) = await client.PostGqlRequest(register, new { request });
        response["errors"].ShouldBeNull();
        var session = response["data"]!["register"]!;
        var id = session["userId"]!.GetValue<string>();
        session["user"]!["username"]!.GetValue<string>().ShouldBe(request.username);
        var (duplicate, _) = await client.PostGqlRequest(register, new { request }, ignoreError: true);
        AssertCaptchaError(duplicate);

        using var authenticated = AnonymousClient;
        authenticated.BaseAddress = new Uri("https://tests.api.geex.tech");
        authenticated.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Local", session["token"]!.GetValue<string>());
        var (current, _) = await authenticated.PostGqlRequest("query { currentUser { id phoneNumber } }");
        current["errors"].ShouldBeNull();
        current["data"]!["currentUser"]!["id"]!.GetValue<string>().ShouldBe(id);
        current["data"]!["currentUser"]!["phoneNumber"]!.GetValue<string>().ShouldBe(phone);
    }

    private static async Task<(string Key, string Code)> SendSms(HttpClient client, string phone, CaptchaPurpose purpose)
    {
        var (result, _) = await client.PostGqlRequest(GenerateSms,
            new { request = new { captchaProvider = "Sms", purpose = purpose.ToString(), smsCaptchaPhoneNumber = phone } });
        result["errors"].ShouldBeNull();
        var captcha = result["data"]!["generateCaptcha"]!;
        captcha["imageBase64"].ShouldBeNull();
        captcha["captchaType"]!.GetValue<string>().ShouldBe(nameof(CaptchaType.Number));
        var code = VirtualSmsStore.Sent.Single(x => x.Phone == phone).Params.Single();
        code.Length.ShouldBe(4);
        return (captcha["key"]!.GetValue<string>(), code);
    }

    private static void AssertCaptchaError(JsonNode response)
    {
        var error = response["errors"]![0]!;
        error["message"]!.GetValue<string>().ShouldContain("验证码");
        error["extensions"]!["code"]!.GetValue<string>().ShouldBe("VALIDATION_ERROR");
    }

    private IDisposable RequirePasswordCaptcha()
    {
        var options = ScopedService.GetRequiredService<AuthenticationModuleOptions>();
        var previous = options.RequirePasswordLoginCaptcha;
        options.RequirePasswordLoginCaptcha = true;
        return new Volo.Abp.DisposeAction(() => options.RequirePasswordLoginCaptcha = previous);
    }
}
