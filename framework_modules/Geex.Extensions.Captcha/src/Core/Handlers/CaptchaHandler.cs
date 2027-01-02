using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Captcha.Abstractions;
using Geex.Extensions.Captcha.Abstractions.Requests;
using Geex.Gql.Types.Scalars;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Geex.MultiTenant;
using MediatX;
using StackExchange.Redis;
using StackExchange.Redis.Extensions.Core;
using StackExchange.Redis.Extensions.Core.Abstractions;

namespace Geex.Extensions.Captcha.Core.Handlers;

public class CaptchaHandler(IRedisDatabase cache, IUnitOfWork uow, ICurrentTenant? currentTenant = null, IOptions<CaptchaModuleOptions>? options = null) :
    IRequestHandler<SendCaptchaRequest, Captcha>, IRequestHandler<SendBusinessCaptcha, Captcha>, ICaptchaVerifier,
    IRequestHandler<ValidateCaptchaRequest, bool>
{
    private static readonly TimeSpan CaptchaLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SmsCooldown = TimeSpan.FromSeconds(60);
    private readonly IDatabase _database = cache.Database;
    private readonly CaptchaModuleOptions _options = options?.Value
        ?? uow.ServiceProvider.GetService<CaptchaModuleOptions>()
        ?? new CaptchaModuleOptions();
    private string Tenant => currentTenant?.Code ?? string.Empty;

    public Task<bool> CanSendSmsAsync(CancellationToken cancellationToken) =>
        uow.ServiceProvider.GetService<ISmsSender>()?.IsAvailableAsync(cancellationToken) ?? Task.FromResult(false);

    public async Task<Captcha> Handle(SendCaptchaRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // pims 兼容：Purpose 缺省按 PasswordLogin（登录图形验证码）。
        var purpose = request.Purpose ?? CaptchaPurpose.PasswordLogin;
        var subject = request.GetAuthenticationSubject();
        var binding = purpose == CaptchaPurpose.PasswordReset
            ? PasswordRecovery.Subject(await PasswordRecovery.FindAccountAsync(uow, subject, cancellationToken))
            : subject;
        return await IssueAsync(purpose, request.CaptchaProvider, binding, request.SmsCaptchaPhoneNumber, cancellationToken);
    }

    Task<Captcha> MediatR.IRequestHandler<SendBusinessCaptcha, Captcha>.Handle(SendBusinessCaptcha request, CancellationToken cancellationToken)
    {
        var provider = uow.BusinessProvider(request.Purpose);
        if (provider == null || string.IsNullOrWhiteSpace(request.Subject) ||
            (provider == CaptchaProvider.Image ? request.Phone != null : !ChinesePhoneNumberType.IsValid(request.Phone)))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请核对业务验证码用途/验证目标和接收手机号.");

        return IssueAsync(request.Purpose, provider, request.Subject, request.Phone, cancellationToken);
    }

    private async Task<Captcha> IssueAsync(CaptchaPurpose purpose, CaptchaProvider provider, string subject,
        string? phone, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tenant = Tenant;
        Captcha captcha = provider == CaptchaProvider.Image ? new ImageCaptcha() : new SmsCaptcha();
        var key = CacheKey(provider, captcha.Key);
        var challenge = Challenge(tenant, purpose, provider, subject, captcha.Code);
        if (captcha is not SmsCaptcha)
        {
            await StoreAsync(key, challenge);
            await cache.SetNamedAsync(captcha, keyOverride: captcha.Key, expireIn: CaptchaLifetime);
            return captcha;
        }

        var cooldown = $"SmsCaptchaCooldown:{tenant}:{phone}";
        // 仅真实发送且启用原生防刷时占冷却锁；锁 TTL 直接取 SmsCooldown，与提示文案的秒数一致。
        var applyCooldown = !_options.BypassValidation && _options.EnableSmsCooldown;
        if (applyCooldown && !await _database.LockTakeAsync(cooldown, captcha.Key, SmsCooldown))
        {
            throw new BusinessException(GeexExceptionType.ValidationFailed,
                message: $"同一手机号 {SmsCooldown.TotalSeconds} 秒内只能发送一次验证码, 请稍后重试.");
        }

        try
        {
            await StoreAsync(key, challenge);
            await cache.SetNamedAsync(captcha, keyOverride: captcha.Key, expireIn: CaptchaLifetime, token: cancellationToken);
            // pims 保留：BypassValidation 时不真实发送短信（开发/测试免短信费用），其余流程不变。
            if (!_options.BypassValidation && !await uow.Request(new SendSmsRequest(phone!, [captcha.Code]), cancellationToken))
            {
                throw new BusinessException(GeexExceptionType.ExternalError, message: "短信发送失败, 请重试.");
            }
        }
        catch (Exception error)
        {
            if (applyCooldown)
                await Task.WhenAll(_database.LockReleaseAsync(key, challenge), _database.LockReleaseAsync(cooldown, captcha.Key));
            else
                await _database.LockReleaseAsync(key, challenge);
            if (error is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            throw new BusinessException(GeexExceptionType.ValidationFailed, error, "短信验证码发送失败, 请重试.");
        }

        if (applyCooldown && !await _database.LockExtendAsync(cooldown, captcha.Key, SmsCooldown))
        {
            await _database.LockReleaseAsync(key, challenge);
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "短信验证码发送超时, 请重新获取.");
        }
        return captcha;
    }

    private async Task StoreAsync(string key, string challenge)
    {
        if (!await _database.StringSetAsync(key, challenge, CaptchaLifetime, when: When.NotExists))
        {
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "验证码生成失败, 请重新获取.");
        }
    }

    /// <summary>pims 旧契约：按缓存中的验证码直接比对并消费（不走 V11 TryConsume 的 subject 绑定，适配小程序等无 subject 场景）。</summary>
    public async Task<bool> Handle(ValidateCaptchaRequest request, CancellationToken cancellationToken)
    {
        if (_options.BypassValidation) return true;
        if (request.CaptchaProvider == CaptchaProvider.Sms)
            return await ValidateLegacyCaptcha<SmsCaptcha>(request);
        if (request.CaptchaProvider == CaptchaProvider.Image)
            return await ValidateLegacyCaptcha<ImageCaptcha>(request);
        throw new ArgumentOutOfRangeException(nameof(request.CaptchaProvider));
    }

    private async Task<bool> ValidateLegacyCaptcha<TCaptcha>(ValidateCaptchaRequest request) where TCaptcha : Captcha
    {
        var captcha = await cache.GetNamedAsync<TCaptcha>(request.CaptchaKey);
        // Image codes mix letters; accept case-insensitive input for better UX.
        var comparison = typeof(TCaptcha) == typeof(ImageCaptcha)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (captcha is null || !string.Equals(captcha.Code, request.CaptchaCode?.Trim(), comparison))
        {
            return false;
        }

        await cache.RemoveNamedAsync<TCaptcha>(request.CaptchaKey);
        return true;
    }

    public async Task<bool> TryConsumeAsync(CaptchaPurpose purpose, string subject, string key, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // pims 保留：BypassValidation 时验证直接通过（开发/测试）。
        if (_options.BypassValidation) return true;
        // LockRelease 用一条原子操作比较完整凭据并删除. 输入不匹配时保留原有效期, 允许纠正.
        var provider = CaptchaRoute.AuthenticationProvider(purpose) ?? uow.BusinessProvider(purpose);
        if (provider == null) return false;
        var released = await _database.LockReleaseAsync(CacheKey(provider, key), Challenge(Tenant, purpose, provider, subject, code));
        if (!released && provider == CaptchaProvider.Image && !string.IsNullOrEmpty(subject))
            // 兼容旧版未绑定账号主体的图片验证码（subject 为空串）。
            released = await _database.LockReleaseAsync(CacheKey(provider, key), Challenge(Tenant, purpose, provider, "", code));
        return released;
    }

    private static string CacheKey(CaptchaProvider provider, string key) =>
        provider == CaptchaProvider.Image ? $"{nameof(ImageCaptcha)}:{key}" : $"{nameof(SmsCaptcha)}:{key}";

    private static string Challenge(string tenant, CaptchaPurpose purpose, CaptchaProvider provider, string subject, string code) =>
        JsonSerializer.Serialize(new
        {
            tenant,
            purpose = purpose.ToString(),
            subject,
            code = provider == CaptchaProvider.Image ? code.ToUpperInvariant() : code,
        });
}
