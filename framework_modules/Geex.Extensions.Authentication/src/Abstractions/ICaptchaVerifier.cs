using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Authentication;

public sealed class CaptchaPurpose : Enumeration<CaptchaPurpose>
{
    public static CaptchaPurpose PasswordLogin { get; } = FromValue(nameof(PasswordLogin));
    public static CaptchaPurpose PasswordReset { get; } = FromValue(nameof(PasswordReset));
    public static CaptchaPurpose Register { get; } = FromValue(nameof(Register));
    public static CaptchaPurpose RegisterAndLinkLogin { get; } = FromValue(nameof(RegisterAndLinkLogin));
}

public interface ICaptchaVerifier
{
    Task<bool> CanSendSmsAsync(CancellationToken cancellationToken) => Task.FromResult(false);

    Task<bool> TryConsumeAsync(CaptchaPurpose purpose, string subject, string key, string code, CancellationToken cancellationToken);
}

public static class CaptchaVerification
{
    public static async Task RequireCaptchaAsync(this IUnitOfWork uow, CaptchaPurpose purpose, string subject,
        string? key, string? code, CancellationToken cancellationToken = default)
    {
        var verifier = uow.ServiceProvider.GetService<ICaptchaVerifier>()
            ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "验证码服务未启用, 请联系管理员.");
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(code) ||
            !await verifier.TryConsumeAsync(purpose, subject, key, code.Trim(), cancellationToken))
        {
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "验证码无效或已过期, 请核对后重试.");
        }
    }
}
