using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Geex;

internal sealed class GeexAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        // 仅加载核心模块的宿主没有默认认证方案, 此时 ChallengeAsync/ForbidAsync 会抛异常.
        if (!authorizeResult.Succeeded && policy.AuthenticationSchemes.Count == 0)
        {
            var schemes = context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
            var scheme = authorizeResult.Challenged
                ? await schemes.GetDefaultChallengeSchemeAsync()
                : await schemes.GetDefaultForbidSchemeAsync();
            if (scheme is null)
            {
                context.Response.StatusCode = authorizeResult.Challenged
                    ? StatusCodes.Status401Unauthorized
                    : StatusCodes.Status403Forbidden;
                return;
            }
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
