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
        var users = uow.Query<IAuthUser>().Where(x => x.PhoneNumber == phoneNumber);
        var matches = (string.IsNullOrEmpty(tenant)
            ? users.Where(x => x.TenantCode == null || x.TenantCode == "")
            : users.Where(x => x.TenantCode == tenant)).Take(2).ToList();
        if (string.IsNullOrWhiteSpace(phoneNumber) || matches is not [{ IsEnable: true } user] ||
            !string.IsNullOrEmpty(tenant) && !uow.Query<ITenant>().Any(x => x.Code == tenant && x.IsEnabled))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "该手机号无法自助找回密码, 请联系管理员.");
        return user;
    }

    // 验证码签发后更换手机号/重设密码/停用时, 原验证码不能用于新的账号状态.
    public static string Subject(IAuthUser user) => $"{user.PhoneNumber}:{user.Id}:{user.SessionStamp}";
}
