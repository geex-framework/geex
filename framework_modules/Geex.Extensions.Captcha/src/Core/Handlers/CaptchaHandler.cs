using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Captcha.Abstractions.Requests;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Requests;
using Microsoft.Extensions.DependencyInjection;
using Geex.MultiTenant;
using MediatX;
using StackExchange.Redis;
using StackExchange.Redis.Extensions.Core.Abstractions;

namespace Geex.Extensions.Captcha.Core.Handlers;

public class CaptchaHandler(IRedisDatabase cache, IUnitOfWork uow, ICurrentTenant? currentTenant = null) :
    IRequestHandler<SendCaptchaRequest, Captcha>, ICaptchaVerifier
{
    private static readonly TimeSpan CaptchaLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SmsCooldown = TimeSpan.FromSeconds(60);
    private readonly IDatabase _database = cache.Database;
    private string Tenant => currentTenant?.Code ?? string.Empty;

    public Task<bool> CanSendSmsAsync(CancellationToken cancellationToken) =>
        uow.ServiceProvider.GetService<ISmsSender>()?.IsAvailableAsync(cancellationToken) ?? Task.FromResult(false);

    public async Task<Captcha> Handle(SendCaptchaRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var subject = request.GetSubject();
        var tenant = Tenant;
        Captcha captcha = request.Purpose == CaptchaPurpose.PasswordLogin ? new ImageCaptcha() : new SmsCaptcha();
        var key = CacheKey(request.Purpose, captcha.Key);
        var binding = request.Purpose == CaptchaPurpose.PasswordReset
            ? PasswordRecovery.Subject(await PasswordRecovery.FindAccountAsync(uow, subject, cancellationToken))
            : subject;
        var challenge = Challenge(tenant, request.Purpose, binding, captcha.Code);
        if (captcha is not SmsCaptcha)
        {
            await StoreAsync(key, challenge);
            return captcha;
        }

        var cooldown = $"SmsCaptchaCooldown:{tenant}:{subject}";
        // 发送期间先占位, 供应商确认后再从成功时刻计时. 只有本次请求能释放或续期.
        if (!await _database.LockTakeAsync(cooldown, captcha.Key, CaptchaLifetime))
        {
            throw new BusinessException(GeexExceptionType.ValidationFailed,
                message: $"同一手机号 {SmsCooldown.TotalSeconds} 秒内只能发送一次验证码, 请稍后重试.");
        }

        try
        {
            await StoreAsync(key, challenge);
            if (!await uow.Request(new SendSmsRequest(subject, [captcha.Code]), cancellationToken))
            {
                throw new BusinessException(GeexExceptionType.ExternalError, message: "短信发送失败, 请重试.");
            }
        }
        catch (Exception error)
        {
            await Task.WhenAll(_database.LockReleaseAsync(key, challenge), _database.LockReleaseAsync(cooldown, captcha.Key));
            if (error is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            throw new BusinessException(GeexExceptionType.ValidationFailed, error, "短信验证码发送失败, 请重试.");
        }

        if (!await _database.LockExtendAsync(cooldown, captcha.Key, SmsCooldown))
        {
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

    public Task<bool> TryConsumeAsync(CaptchaPurpose purpose, string subject, string key, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // LockRelease 用一条原子操作比较完整凭据并删除. 输入不匹配时保留原有效期, 允许纠正.
        return _database.LockReleaseAsync(CacheKey(purpose, key), Challenge(Tenant, purpose, subject, code));
    }

    private static string CacheKey(CaptchaPurpose purpose, string key) =>
        purpose == CaptchaPurpose.PasswordLogin ? $"{nameof(ImageCaptcha)}:{key}" : $"{nameof(SmsCaptcha)}:{key}";

    private static string Challenge(string tenant, CaptchaPurpose purpose, string subject, string code) =>
        JsonSerializer.Serialize(new
        {
            tenant,
            purpose = purpose.ToString(),
            subject,
            code = purpose == CaptchaPurpose.PasswordLogin ? code.ToUpperInvariant() : code,
        });
}
