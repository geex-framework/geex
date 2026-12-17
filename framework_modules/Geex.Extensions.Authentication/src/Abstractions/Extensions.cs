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
