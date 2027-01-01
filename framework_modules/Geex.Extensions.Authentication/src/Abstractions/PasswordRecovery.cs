using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Authentication;

public static class PasswordRecovery
{
    public static Task<bool> IsAvailableAsync(IUnitOfWork uow, CancellationToken cancellationToken) =>
        uow.ServiceProvider.GetService<ICaptchaVerifier>()?.CanSendSmsAsync(cancellationToken) ?? Task.FromResult(false);

    public static async Task<IAuthUser> FindAccountAsync(IUnitOfWork uow, string phoneNumber, CancellationToken cancellationToken)
    {
        if (!await IsAvailableAsync(uow, cancellationToken))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "短信找回密码未启用, 请联系管理员.");

        var tenant = uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
        // 与 MatchUserIdentifier 同口径：仅 PIMS 宿主沿用空宿主全局放行。
        var accounts = uow.Query<IAuthUser>();
        if (!string.IsNullOrEmpty(tenant) ||
            uow.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled != true)
            accounts = accounts.InTenant(tenant);
        var matches = accounts.Where(x => x.PhoneNumber == phoneNumber).Take(2).ToList();
        if (string.IsNullOrWhiteSpace(phoneNumber) || matches is not [{ IsEnable: true } user] ||
            !string.IsNullOrEmpty(tenant) && !uow.Query<ITenant>().Any(x => x.Code == tenant && x.IsEnabled))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "该手机号无法自助找回密码, 请联系管理员.");
        return user;
    }

    // 验证码签发后更换手机号/重设密码/停用时, 原验证码不能用于新的账号状态.
    public static string Subject(IAuthUser user) => $"{user.PhoneNumber}:{user.Id}:{user.SessionStamp}";
}
