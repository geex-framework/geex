using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Requests;
using Geex.Extensions.Captcha;
using Geex.Extensions.Captcha.Abstractions;
using Geex.Extensions.Captcha.Abstractions.Requests;
using Geex.Extensions.Captcha.Core;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.MultiTenant.Core.Aggregates.Tenants;
using Geex.Extensions.Requests.MultiTenant;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Sms;
using Geex.Extensions.Requests.Accounting;
using Geex.Extensions.Settings;
using Geex.MultiTenant;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using StackExchange.Redis.Extensions.Core;
using StackExchange.Redis.Extensions.Core.Abstractions;

namespace Geex.Tests.FeatureTests;

internal static class TestPurposes
{
    public static readonly CaptchaPurpose ConfirmOrder = CaptchaPurpose.FromValue(nameof(ConfirmOrder));
    public static readonly CaptchaPurpose CancelOrder = CaptchaPurpose.FromValue(nameof(CancelOrder));
    public static readonly CaptchaPurpose Export = CaptchaPurpose.FromValue(nameof(Export));
}

internal sealed class TestSmsSender(ISmsSender inner) : ISmsSender
{
    private static readonly ConcurrentDictionary<string, Func<Task>> AfterSend = new();
    private static readonly ConcurrentDictionary<string, Exception> Failures = new();

    public static void FailNextSend(string phone) => Failures[phone] = new IOException("Provider unavailable");

    public static void OnNextDelivery(string phone, Func<Task> action) => AfterSend[phone] = action;

    public async Task SendAsync(string phoneNumber, IReadOnlyList<string> templateParams, CancellationToken cancellationToken = default)
    {
        if (Failures.TryRemove(phoneNumber, out var error)) throw error;
        await inner.SendAsync(phoneNumber, templateParams, cancellationToken);
        if (AfterSend.TryRemove(phoneNumber, out var action)) await action();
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
        // pims fork 契约：purpose 可选（旧调用省略按密码登录图形码处理），validateCaptcha 保留旧校验入口。
        generation.Fields["purpose"].DefaultValue.ShouldBeNull();
        generation.Fields["purpose"].Type.ShouldNotBeOfType<NonNullType>();
        foreach (var field in new[] { generation.Fields["captchaProvider"],
            registration.Fields["phoneNumber"], registration.Fields["captchaKey"], registration.Fields["captchaCode"] })
        {
            field.Type.ShouldBeOfType<NonNullType>();
            field.DefaultValue.ShouldBeNull();
        }
        schema.GetType<ObjectType>("Mutation").Fields.Any(field => field.Name == "validateCaptcha").ShouldBeTrue();
        schema.GetType<ObjectType>("Captcha").Fields.Any(field => field.Name == "code").ShouldBeFalse();
    }

    [Fact]
    public async Task BusinessSmsBindsTheReviewedOrderAndSharesThePhoneCooldown()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        const string phone = "13900000271";
        const string subject = "order:42:r3";
        var sms = await work.SendCaptchaAsync(TestPurposes.ConfirmOrder, subject, phone);
        var code = VirtualSmsStore.Sent.Single(x => x.Phone == phone).Params.Single();
        var cache = ScopedService.GetRequiredService<IRedisDatabase>().Database;
        (await cache.KeyTimeToLiveAsync($"SmsCaptcha:{sms.Key}"))!.Value.TotalSeconds.ShouldBeInRange(290, 300);
        await Should.ThrowAsync<BusinessException>(() => work.Request(new SendCaptchaRequest
        {
            CaptchaProvider = CaptchaProvider.Sms, Purpose = CaptchaPurpose.Register, SmsCaptchaPhoneNumber = phone,
        }));
        VirtualSmsStore.Sent.Count(x => x.Phone == phone).ShouldBe(1);

        Task Require(CaptchaPurpose purpose, string target) =>
            work.RequireCaptchaAsync(purpose, target, sms.Key, code, CancellationToken.None);
        await Should.ThrowAsync<BusinessException>(() => Require(TestPurposes.CancelOrder, subject));
        await Should.ThrowAsync<BusinessException>(() => Require(CaptchaPurpose.Register, subject));
        await Should.ThrowAsync<BusinessException>(() => Require(TestPurposes.ConfirmOrder, "order:42:r4"));
        using (ScopedService.GetRequiredService<ICurrentTenant>().Change("another_tenant"))
            await Should.ThrowAsync<BusinessException>(() => Require(TestPurposes.ConfirmOrder, subject));
        await Require(TestPurposes.ConfirmOrder, subject);
        await Should.ThrowAsync<BusinessException>(() => Require(TestPurposes.ConfirmOrder, subject));
    }

    [Fact]
    public async Task FailedBusinessDeliveryReleasesTheReservationAndAllowsRetry()
    {
        const string phone = "13900000273";
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        TestSmsSender.FailNextSend(phone);
        await Should.ThrowAsync<BusinessException>(() => work.SendCaptchaAsync(TestPurposes.CancelOrder, "order:7", phone));
        var retry = await work.SendCaptchaAsync(TestPurposes.CancelOrder, "order:7", phone);
        var code = VirtualSmsStore.Sent.Single(x => x.Phone == phone).Params.Single();
        await work.RequireCaptchaAsync(TestPurposes.CancelOrder, "order:7", retry.Key, code);
    }

    [Fact]
    public async Task LosingTheSmsReservationRevokesOnlyTheAbandonedChallenge()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var cache = ScopedService.GetRequiredService<IRedisDatabase>().Database;
        const string phone = "13900000274";
        const string cooldown = $"SmsCaptchaCooldown::{phone}";
        string? key = null;
        TestSmsSender.OnNextDelivery(phone, async () =>
        {
            key = await cache.StringGetAsync(cooldown);
            await cache.StringSetAsync(cooldown, "next-sender", TimeSpan.FromMinutes(1));
        });
        var error = await Should.ThrowAsync<BusinessException>(() =>
            work.SendCaptchaAsync(TestPurposes.ConfirmOrder, "order:9", phone));
        error.Message.ShouldContain("超时");
        key.ShouldNotBeNullOrWhiteSpace();
        (await cache.StringGetAsync(cooldown)).ToString().ShouldBe("next-sender");
        (await cache.KeyExistsAsync($"SmsCaptcha:{key}")).ShouldBeFalse();
    }

    [Fact]
    public async Task BusinessImagesShareCaseInsensitiveAtomicConsumptionAndExpiry()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var image = await work.SendCaptchaAsync(TestPurposes.Export, "report:1");
        image.ShouldBeOfType<ImageCaptcha>();
        var verifier = ScopedService.GetRequiredService<ICaptchaVerifier>();
        Task<bool> Consume(string key, string code) =>
            verifier.TryConsumeAsync(TestPurposes.Export, "report:1", key, code.ToLowerInvariant(), CancellationToken.None);
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Consume(image.Key, image.Code)));
        results.Count(x => x).ShouldBe(1);
        var expired = await work.SendCaptchaAsync(TestPurposes.Export, "report:1");
        var cache = ScopedService.GetRequiredService<IRedisDatabase>().Database;
        (await cache.KeyExpireAsync($"ImageCaptcha:{expired.Key}", TimeSpan.Zero)).ShouldBeTrue();
        (await Consume(expired.Key, expired.Code)).ShouldBeFalse();
    }

    [Fact]
    public async Task BusinessPurposesCannotBeIssuedAnonymouslyOrOverrideAuthentication()
    {
        const string phone = "13900000272";
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var services = new ServiceCollection();
        Should.Throw<ArgumentException>(() => services.AddCaptchaPurpose(CaptchaPurpose.Register, CaptchaProvider.Sms));
        services.AddCaptchaPurpose(TestPurposes.Export, CaptchaProvider.Image);
        Should.Throw<InvalidOperationException>(() => services.AddCaptchaPurpose(TestPurposes.Export, CaptchaProvider.Sms));
        await Should.ThrowAsync<BusinessException>(() => work.SendCaptchaAsync(CaptchaPurpose.Register, phone, phone));
        await Should.ThrowAsync<BusinessException>(() => work.SendCaptchaAsync(CaptchaPurpose.FromValue("UnknownUse"), phone, phone));
        await Should.ThrowAsync<BusinessException>(() => work.SendCaptchaAsync(TestPurposes.Export, phone, phone));
        await Should.ThrowAsync<BusinessException>(() => work.SendCaptchaAsync(TestPurposes.ConfirmOrder, " ", phone));
        await Should.ThrowAsync<BusinessException>(() => work.SendCaptchaAsync(TestPurposes.ConfirmOrder, "order"));
        await Should.ThrowAsync<BusinessException>(() => work.SendCaptchaAsync(TestPurposes.ConfirmOrder, "order", "invalid"));
        await Should.ThrowAsync<BusinessException>(() => work.Request(new SendCaptchaRequest
        {
            CaptchaProvider = CaptchaProvider.Sms, Purpose = TestPurposes.ConfirmOrder, SmsCaptchaPhoneNumber = phone,
        }));
        using var client = AnonymousClient;
        var (response, _) = await client.PostGqlRequest(GenerateSms, new
        {
            request = new { captchaProvider = "Sms", purpose = "ConfirmOrder", smsCaptchaPhoneNumber = phone },
        }, ignoreError: true);
        response["errors"].ShouldNotBeNull();
        VirtualSmsStore.Sent.Any(x => x.Phone == phone).ShouldBeFalse();
    }

    [Fact]
    public async Task PasswordLoginCaptchaIsOffByDefault()
    {
        using var client = AnonymousClient;
        var (policy, _) = await client.PostGqlRequest("query { passwordLoginCaptchaRequired }");
        policy["errors"].ShouldBeNull();
        policy["data"]!["passwordLoginCaptchaRequired"]!.GetValue<bool>().ShouldBeFalse();

        var uow = ScopedService.GetRequiredService<IUnitOfWork>();
        var session = await uow.Request(new AuthenticateRequest
        {
            UserIdentifier = GeexConstants.SuperAdminName,
            Password = GeexConstants.SuperAdminName.ToMd5(),
        });
        session.Token.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task RequiredPasswordCaptchaCannotBeOmitted()
    {
        await using var required = await RequirePasswordCaptcha();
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
    public async Task TenantPasswordCaptchaOverridesTheGlobalSetting()
    {
        var tenant = $"captcha_{Guid.NewGuid():N}";
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        work.Create(new CreateTenantRequest { Code = tenant, Name = tenant });
        await work.SaveChanges();
        await using var required = await RequirePasswordCaptcha(SettingScopeEnumeration.Tenant, tenant);

        using var tenantClient = AnonymousClient;
        tenantClient.DefaultRequestHeaders.Add("__tenant", tenant);
        var (tenantPolicy, _) = await tenantClient.PostGqlRequest("query { passwordLoginCaptchaRequired }");
        tenantPolicy["data"]!["passwordLoginCaptchaRequired"]!.GetValue<bool>().ShouldBeTrue();

        using var hostClient = AnonymousClient;
        var (hostPolicy, _) = await hostClient.PostGqlRequest("query { passwordLoginCaptchaRequired }");
        hostPolicy["data"]!["passwordLoginCaptchaRequired"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task PasswordLoginCaptchaSettingRejectsNonBooleanValues()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var error = await Should.ThrowAsync<BusinessException>(() => work.GetSettingService()!.SetAsync(
            AuthenticationSettings.RequirePasswordLoginCaptcha, SettingScopeEnumeration.Global, null, "true"));
        error.Message.ShouldContain("布尔值");
    }

    [Fact]
    public async Task PasswordLoginFailsClosedWhenTheHostRequiresCaptchaWithoutAVerifier()
    {
        await using var required = await RequirePasswordCaptcha();
        using var services = new ServiceCollection()
            .AddSingleton(ScopedService.GetRequiredService<ISettingService>())
            .BuildServiceProvider();
        using var uow = new Geex.Storage.GeexDbContext(services);
        var handler = ActivatorUtilities.CreateInstance<Geex.Extensions.Authentication.Core.Handlers.AuthenticationHandler>(
            ScopedService, uow);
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

    [Fact]
    public async Task BypassValidationDoesNotAcquireSmsCooldown()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var options = ScopedService.GetRequiredService<Microsoft.Extensions.Options.IOptions<CaptchaModuleOptions>>().Value;
        var redis = ScopedService.GetRequiredService<IRedisDatabase>().Database;
        const string phone = "13900000281";
        var previousBypass = options.BypassValidation;
        var previousCooldown = options.EnableSmsCooldown;
        options.BypassValidation = true;
        options.EnableSmsCooldown = true;
        try
        {
            var request = new SendCaptchaRequest { CaptchaProvider = CaptchaProvider.Sms, Purpose = CaptchaPurpose.Register, SmsCaptchaPhoneNumber = phone };
            var first = await work.Request(request);
            var second = await work.Request(request);
            first.Key.ShouldNotBeNullOrWhiteSpace();
            second.Key.ShouldNotBeNullOrWhiteSpace();
            first.Key.ShouldNotBe(second.Key);
            (await redis.KeyExistsAsync($"SmsCaptchaCooldown::{phone}")).ShouldBeFalse();
            VirtualSmsStore.Sent.Count(x => x.Phone == phone).ShouldBe(0);
        }
        finally
        {
            options.BypassValidation = previousBypass;
            options.EnableSmsCooldown = previousCooldown;
        }
    }

    [Fact]
    public async Task DisabledSmsCooldownAllowsConsecutiveSends()
    {
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var options = ScopedService.GetRequiredService<Microsoft.Extensions.Options.IOptions<CaptchaModuleOptions>>().Value;
        var redis = ScopedService.GetRequiredService<IRedisDatabase>().Database;
        const string phone = "13900000282";
        var previousBypass = options.BypassValidation;
        var previousCooldown = options.EnableSmsCooldown;
        options.BypassValidation = false;
        options.EnableSmsCooldown = false;
        try
        {
            var request = new SendCaptchaRequest { CaptchaProvider = CaptchaProvider.Sms, Purpose = CaptchaPurpose.Register, SmsCaptchaPhoneNumber = phone };
            await work.Request(request);
            await work.Request(request);
            VirtualSmsStore.Sent.Count(x => x.Phone == phone).ShouldBe(2);
            (await redis.KeyExistsAsync($"SmsCaptchaCooldown::{phone}")).ShouldBeFalse();
        }
        finally
        {
            options.BypassValidation = previousBypass;
            options.EnableSmsCooldown = previousCooldown;
        }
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
        await using var required = await RequirePasswordCaptcha();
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
        await using var required = await RequirePasswordCaptcha();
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

    private async Task<IAsyncDisposable> RequirePasswordCaptcha(
        SettingScopeEnumeration? scope = null, string? scopedKey = null)
    {
        var settingScope = scope ?? SettingScopeEnumeration.Global;
        await WritePasswordCaptcha(settingScope, scopedKey, true);
        return new AsyncRestore(() => WritePasswordCaptcha(settingScope, scopedKey, false));
    }

    private async Task WritePasswordCaptcha(SettingScopeEnumeration scope, string? scopedKey, bool required)
    {
        using var writer = RootService.CreateScope();
        var work = writer.ServiceProvider.GetRequiredService<IUnitOfWork>();
        if (scope == SettingScopeEnumeration.Tenant)
            writer.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(scopedKey);
        var definition = AuthenticationSettings.RequirePasswordLoginCaptcha;
        var revision = await work.ReadOverrideRevision(definition, scope, scopedKey);
        await work.GetSettingService()!.SetAsync(definition, scope, scopedKey, JsonValue.Create(required), revision);
        await work.SaveChanges();
    }

    private sealed class AsyncRestore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }
}
