using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;

namespace Geex.Extensions.Authentication.Core.Utils
{
    public class IdsvrMiddleware : IMiddleware
    {
        public async Task Authorize(HttpContext context, RequestDelegate requestDelegate)
        {
            var request = context.GetOpenIddictServerRequest() ??
                throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");
            if (!request.AccessToken.IsNullOrEmpty())
            {
                var result = await context.AuthenticateAsync(LocalAuthHandler.SchemeName);
                if (!result.Succeeded)
                {
                    await Challenge(context);
                    return;
                }
                context.User = result.Principal;
            }

            if (context.User.Identity is { IsAuthenticated: true } && context.User.HasClaim(c => c.Type == SessionBinding.ClaimType))
            {
                var principal = SessionBinding.CreatePrincipal(context.User);
                principal.SetScopes(request.GetScopes());
                await context.SignInAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, principal);
                // 临时登录仅将授权码交给当前标签页. 同站点的其他标签页不能再通过 Cookie 换取授权码.
                if (request.GetParameter("geex_tab_only")?.ToString() == "1")
                    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                else
                    await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
                return;
            }
            await Challenge(context);
        }

        private static async Task Challenge(HttpContext context)
        {
            await context.ChallengeAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme,
                properties: new AuthenticationProperties
                {
                    RedirectUri = context.Request.PathBase + context.Request.Path + QueryString.Create(
                        context.Request.HasFormContentType ? context.Request.Form.ToList() : context.Request.Query.ToList())
                });
        }

        /// <inheritdoc />
        public async Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
            // checksession is now handled separately, no need to check here

            var path = context.GetOpenIddictServerEndpointType();
            switch (path)
            {
                case OpenIddictServerEndpointType.Authorization:
                    await this.Authorize(context, next);
                    break;
                case OpenIddictServerEndpointType.Unknown:
                    break;
                case OpenIddictServerEndpointType.Token:
                    await this.Token(context, next);
                    break;
                case OpenIddictServerEndpointType.Logout:
                    await Logout(context);
                    break;
                case OpenIddictServerEndpointType.Configuration:
                    break;
                case OpenIddictServerEndpointType.Cryptography:
                    break;
                case OpenIddictServerEndpointType.Userinfo:
                    await this.UserInfo(context, next);
                    break;
                case OpenIddictServerEndpointType.Introspection:
                    break;
                case OpenIddictServerEndpointType.Revocation:
                    break;
                case OpenIddictServerEndpointType.Device:
                    break;
                case OpenIddictServerEndpointType.Verification:
                    await this.Verification(context, next);
                    break;
                default:
                    await next(context);
                    break;
            }
        }

        private async Task Verification(HttpContext context, RequestDelegate next)
        {
            var request = context.GetOpenIddictServerRequest() ??
                throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

            // Retrieve the user principal stored in the authentication cookie
            var result = await context.AuthenticateAsync();

            if (!result.Succeeded || !result.Principal.HasClaim(c => c.Type == SessionBinding.ClaimType))
            {
                await Challenge(context);
                return;
            }

            var claimsPrincipal = SessionBinding.CreatePrincipal(result.Principal);
            claimsPrincipal.SetScopes(request.GetScopes());

            // Sign in the user
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, claimsPrincipal);
        }

        private static async Task Logout(HttpContext context)
        {
            var uow = context.RequestServices.GetRequiredService<IUnitOfWork>();
            if (uow.GetCurrentUser()?.Session is { } session && await session.RevokeAsync(context.RequestAborted))
                await uow.SaveChanges(context.RequestAborted);
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

            await context.SignOutAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        private async Task UserInfo(HttpContext context, RequestDelegate requestDelegate)
        {
            var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            if (!result.Succeeded || !await SessionBinding.IsCurrentAsync(context, result.Principal))
            {
                await context.ChallengeAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme,
                    new AuthenticationProperties
                    {
                        Items = { [OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.InvalidToken }
                    });
                return;
            }
            await context.Response.WriteAsJsonAsync(result.Principal.Claims.Where(x => x.Type != SessionBinding.ClaimType)
                .GroupBy(x => x.Type).ToDictionary(x => x.Key, x => string.Join(',', x.Select(y => y.Value))));
        }

        private async Task Token(HttpContext context, RequestDelegate requestDelegate)
        {
            var request = context.GetOpenIddictServerRequest() ??
                          throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

            ClaimsPrincipal claimsPrincipal;

            if (request.IsClientCredentialsGrantType())
            {
                // Note: the client credentials are automatically validated by OpenIddict:
                // if client_id or client_secret are invalid, this action won't be invoked.

                var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

                // Subject (sub) is a required field, we use the client id as the subject identifier here.
                identity.AddClaim(OpenIddictConstants.Claims.Subject, request.ClientId ?? throw new InvalidOperationException());

                identity.AddClaim(new Claim(SessionBinding.ClientClaim, request.ClientId)
                    .SetDestinations(OpenIddictConstants.Destinations.AccessToken));

                claimsPrincipal = new ClaimsPrincipal(identity);
                claimsPrincipal.SetScopes(request.GetScopes());
            }
            else
            {
                var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                if (!result.Succeeded || !await SessionBinding.IsCurrentAsync(context, result.Principal))
                {
                    await context.ForbidAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme,
                        new AuthenticationProperties
                        {
                            Items = { [OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.InvalidGrant }
                        });
                    return;
                }
                claimsPrincipal = result.Principal;
            }

            // Use OpenIddict authentication scheme to generate and return tokens
            await context.SignInAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, claimsPrincipal);
        }
    }
}
