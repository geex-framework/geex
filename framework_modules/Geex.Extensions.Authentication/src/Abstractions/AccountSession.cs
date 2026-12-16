using System;
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authentication.Core.Utils;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Authentication;

public record AccountSession(string Id, LoginProviderEnum LoginProvider, DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt, bool IsCurrent)
{
    internal static IEnumerable<(UserSession Session, AccountSession View)> ForCurrentUser(IUnitOfWork uow)
    {
        var current = uow.GetCurrentUser()?.Session
            ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "会话已失效, 请重新登录.");
        var handler = uow.ServiceProvider.GetRequiredService<GeexJwtSecurityTokenHandler>();
        var sessions = uow.Query<UserSession>().Where(x => x.UserId == current.UserId).ToList();
        foreach (var session in sessions.OrderByDescending(x => x.LastUpdatedOn))
        {
            if (session.UserStamp != current.UserStamp || session.TenantStamp != current.TenantStamp ||
                !handler.CanReadToken(session.Token)) continue;
            var jwt = handler.ReadJwtToken(session.Token);
            if (jwt.ValidTo <= DateTime.UtcNow || string.IsNullOrEmpty(jwt.Id)) continue;
            // 同一渠道重新登录会复用数据库记录. 对外使用本次签发的 jti, 防止旧页面撤销新会话.
            yield return (session, new AccountSession(jwt.Id, session.LoginProvider, jwt.IssuedAt, jwt.ValidTo,
                session.Token == current.Token));
        }
    }
}
