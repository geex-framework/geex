using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication.Core.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;

namespace Geex.Extensions.Authentication.Core.Utils;

internal static class SessionBinding
{
    internal const string ClaimType = "geex_session";
    internal const string ClientClaim = "geex_client_credentials";

    internal static bool IsClient(ClaimsPrincipal principal) =>
        principal.FindUserId() is { Length: > 0 } subject && principal.HasClaim(ClientClaim, subject);

    internal static Task<bool> IsCurrentAsync(HttpContext context, ClaimsPrincipal? principal) =>
        IsCurrentAsync(context.RequestServices.GetRequiredService<IUnitOfWork>(), principal, context.RequestAborted);

    internal static async Task<bool> IsCurrentAsync(
        IUnitOfWork uow, ClaimsPrincipal? principal, CancellationToken cancellationToken)
    {
        if (principal?.Identity is not ClaimsIdentity identity || identity.FindUserId() is not { Length: > 0 } id ||
            identity.FindFirst(ClaimType)?.Value is not { Length: > 0 } binding) return false;

        var provider = identity.GetLoginProvider();
        var allowDisabled = provider.Value == "WechatMiniProgram" &&
            uow.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true;
        return await UserSession.IsActiveAsync(uow, id, provider, binding, cancellationToken, allowDisabled);
    }

    internal static bool Matches(this UserSession session, ClaimsIdentity? identity) =>
        identity?.FindFirst(ClaimType)?.Value == UserSession.TokenBinding(session.Token);

    internal static ClaimsPrincipal CreatePrincipal(ClaimsPrincipal authenticated)
    {
        // Only carry the verified binding. Supplementary claims are refreshed on each request.
        var principal = authenticated.Clone(claim => claim.Type is ClaimType or GeexClaimType._Provider
            or GeexClaimType._Sub or "iss" or "aud" or "iat" or "nbf" or "exp" or "jti");
        principal.SetDestinations(claim => claim.Type is ClaimType or GeexClaimType._Provider
            ? [OpenIddictConstants.Destinations.AccessToken] : []);
        return principal;
    }
}
