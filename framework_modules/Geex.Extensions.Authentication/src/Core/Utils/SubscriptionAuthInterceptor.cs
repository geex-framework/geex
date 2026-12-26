using System;
using System.Collections.Generic;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HotChocolate;
using HotChocolate.AspNetCore;
using HotChocolate.AspNetCore.Subscriptions;
using HotChocolate.AspNetCore.Subscriptions.Protocols;
using HotChocolate.Execution;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Net.Http.Headers;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;

namespace Geex.Extensions.Authentication.Core.Utils
{
    public class SubscriptionAuthInterceptor : DefaultSocketSessionInterceptor
    {
        private const int Unauthorized = 4401;
        public static readonly string HTTP_CONTEXT_WEBSOCKET_AUTH_KEY = "websocket-auth-token";
        public TokenValidationParameters TokenValidationParameters { get; }

        public SubscriptionAuthInterceptor(TokenValidationParameters tokenValidationParameters, GeexJwtSecurityTokenHandler tokenHandler, IAuthenticationSchemeProvider schemes)
        {
            TokenValidationParameters = tokenValidationParameters;
        }

        /// <inheritdoc />
        public override async ValueTask<ConnectionStatus> OnConnectAsync(ISocketSession session, IOperationMessagePayload connectionInitMessage,
            CancellationToken cancellationToken = default)
        {
            if (connectionInitMessage is not OperationMessage<JsonElement?> { Payload: { ValueKind: JsonValueKind.Object } payload } ||
                !(payload.TryGetProperty(HeaderNames.Authorization, out var header) || payload.TryGetProperty("authorization", out header)) ||
                header.ValueKind != JsonValueKind.String || !AuthenticationHeaderValue.TryParse(header.GetString(), out var authorization) ||
                !authorization.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(authorization.Parameter))
                return ConnectionStatus.Reject("Unauthorized");

            var context = session.Connection.HttpContext;
            // OpenIddict can reuse the authentication result from the HTTP upgrade.
            var authenticatedOnUpgrade = AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var initial) &&
                initial.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase);
            if (authenticatedOnUpgrade && !authorization.Equals(initial))
                return ConnectionStatus.Reject("Unauthorized");

            context.Request.Headers.Authorization = authorization.ToString();
            var result = await context.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
            if (result.Principal?.Identity?.IsAuthenticated != true ||
                authenticatedOnUpgrade && !await IsCurrentAsync(context, result.Principal, cancellationToken))
                return ConnectionStatus.Reject("Unauthorized");

            context.User = result.Principal;
            context.Items[HTTP_CONTEXT_WEBSOCKET_AUTH_KEY] = authorization.Parameter;
            return ConnectionStatus.Accept();
        }

        /// <inheritdoc />
        public override async ValueTask OnRequestAsync(ISocketSession session, string operationSessionId, IQueryRequestBuilder requestBuilder,
            CancellationToken cancellationToken = default)
        {
            await EnsureSessionAsync(session, cancellationToken);
            await base.OnRequestAsync(session, operationSessionId, requestBuilder, cancellationToken);
        }

        /// <inheritdoc />
        public override async ValueTask<IQueryResult> OnResultAsync(ISocketSession session, string operationSessionId, IQueryResult result,
            CancellationToken cancellationToken = default)
        {
            await EnsureSessionAsync(session, cancellationToken);
            return result;
        }

        private static async ValueTask EnsureSessionAsync(ISocketSession session, CancellationToken cancellationToken)
        {
            var context = session.Connection.HttpContext;
            if (!context.Items.ContainsKey(HTTP_CONTEXT_WEBSOCKET_AUTH_KEY) ||
                await IsCurrentAsync(context, context.User, cancellationToken)) return;

            await session.Connection.CloseAsync("Unauthorized", Unauthorized, cancellationToken);
            throw new GraphQLException("Unauthorized");
        }

        private static async Task<bool> IsCurrentAsync(HttpContext context, ClaimsPrincipal principal, CancellationToken cancellationToken)
        {
            if (principal.Identity?.IsAuthenticated != true || principal.GetExpirationDate() <= DateTimeOffset.UtcNow) return false;
            if (SessionBinding.IsClient(principal)) return true;

            // The socket scope can still track the user and tenant from the handshake.
            using var scope = context.RequestServices.CreateScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            return await SessionBinding.IsCurrentAsync(uow, principal, cancellationToken);
        }

        /// <inheritdoc />
        public override ValueTask<IReadOnlyDictionary<string, object?>?> OnPingAsync(ISocketSession session, IOperationMessagePayload pingMessage,
            CancellationToken cancellationToken = default) => new(pingMessage.As<IReadOnlyDictionary<string, object?>>());
    }
}
