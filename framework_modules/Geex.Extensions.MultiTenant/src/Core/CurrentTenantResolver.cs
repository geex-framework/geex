using System.Security.Claims;
using System.Security.Principal;
using System.Threading;

using Geex.Extensions.MultiTenant.Api;

using Microsoft.AspNetCore.Http;

namespace Geex.Extensions.MultiTenant.Core
{
    public class CurrentTenantResolver(IHttpContextAccessor httpContextAccessor, LegacyIdentityBehaviorOptions? legacy = null) : ICurrentTenantResolver
    {
        private readonly Lock _gate = new();
        private string? _selection;
        private volatile string? _boundTenant;

        /// <inheritdoc />
        public string Resolve()
        {
            if (_boundTenant is { } tenant) return tenant;

            lock (_gate)
            {
                if (_boundTenant != null) return _boundTenant;
                var context = httpContextAccessor.HttpContext;
                if (context == null) return "";

                // An early lookup during authentication must not bind an anonymous selection to the account.
                var identity = context.User.Identity;
                var code = ReadTenant(context.Request, identity);
                if (identity?.IsAuthenticated == true && !context.WebSockets.IsWebSocketRequest)
                    _boundTenant = code;
                return code;
            }
        }

        internal void Bind(HttpContext context)
        {
            lock (_gate)
                _boundTenant = ReadTenant(context.Request, context.User.Identity);
        }

        private string ReadTenant(HttpRequest request, IIdentity? identity)
        {
            if (identity?.IsAuthenticated == true && identity.FindUserId() != GeexConstants.SuperAdminId)
            {
                var claim = identity.FindTenantCode();
                if (legacy?.Enabled != true || !string.IsNullOrEmpty(claim)) return claim ?? "";
            }

            return _selection ??= ReadSelection(request);
        }

        private static string ReadSelection(HttpRequest request)
        {
            if (request.Query.TryGetValue("__tenant", out var query)) return query.ToString();
            if (request.Headers.TryGetValue("__tenant", out var header)) return header.ToString();
            return request.Cookies["__tenant"] ?? "";
        }
    }
}
