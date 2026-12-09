using System.Security.Claims;
using System.Threading.Tasks;

using Geex.Extensions.Authentication.Core.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace Geex.Extensions.Authentication.Core.Utils;

internal static class GeexCookieSession
{
    internal const string SessionIdKey = ".geex.session-id";

    internal static IMongoCollection<UserSession> GetSessionCollection(HttpContext context)
        => context.RequestServices.GetRequiredService<IUnitOfWork>().DbContext.Collection<UserSession>()
            .WithReadPreference(ReadPreference.Primary);

    internal static AuthenticationProperties? BoundProperties(AuthenticateResult result)
    {
        if (result.Ticket?.AuthenticationScheme is LocalAuthHandler.SchemeName or CookieAuthenticationDefaults.AuthenticationScheme
            && result.Properties?.GetString(SessionIdKey) is { Length: > 0 } sessionId)
        {
            var properties = new AuthenticationProperties();
            properties.SetString(SessionIdKey, sessionId);
            return properties;
        }
        return null;
    }

    internal static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var sessionId = context.Properties.GetString(SessionIdKey);
        if (!string.IsNullOrEmpty(sessionId) && context.Principal?.Identity is ClaimsIdentity identity
            && context.Principal.FindUserId() is { Length: > 0 } userId)
        {
            var provider = identity.GetLoginProvider();
            var sessions = GetSessionCollection(context.HttpContext);
            if (await sessions.Find(x => x.Id == sessionId && x.UserId == userId && x.LoginProvider == provider)
                .AnyAsync(context.HttpContext.RequestAborted))
                return;
        }

        context.RejectPrincipal();
    }
}
