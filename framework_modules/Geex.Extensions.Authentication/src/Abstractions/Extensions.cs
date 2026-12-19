using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

using Geex.Extensions.Authentication.Core.Entities;

using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Authentication
{
  public static class Extensions
  {
    public static ICurrentUser? GetCurrentUser(this IUnitOfWork uow)
        => uow.ServiceProvider.GetService<ICurrentUser>();

    public static async Task RequirePermission(this IUnitOfWork work, AppPermission permission)
    {
        var id = work.GetCurrentUser()?.UserId;
        if (string.IsNullOrEmpty(id) || !await work.Request(new CheckSubjectPermissionRequest(id, permission)))
            throw new BusinessException(GeexExceptionType.Forbidden, message: "当前账号没有执行该操作的权限.");
    }

    public static UserSession? GetSessionFromDb(this IAuthUser user, LoginProviderEnum provider)
    {
      return user.DbContext.Query<UserSession>()
           .FirstOrDefault(x => x.UserId == user.Id && x.LoginProvider == provider);
    }

    public static Task<UserSession> BeginSessionAsync(
        this IAuthUser user,
        LoginProviderEnum provider,
        string token,
        CancellationToken cancellationToken = default)
        => UserSession.StartAsync(user, provider, token, cancellationToken);

    public static LoginProviderEnum GetLoginProvider(this ClaimsIdentity? identity)
    {
      var providerValue = identity?.Claims
          .FirstOrDefault(x => x.Type == GeexClaimType._Provider)?.Value;
      return providerValue.IsNullOrEmpty()
          ? LoginProviderEnum.Local
          : LoginProviderEnum.FromValue(providerValue);
    }
  }
}
