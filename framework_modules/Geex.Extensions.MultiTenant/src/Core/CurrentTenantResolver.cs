using System;
using System.Security.Claims;

using Geex.Extensions.MultiTenant.Api;

using Microsoft.AspNetCore.Http;

namespace Geex.Extensions.MultiTenant.Core
{
    public class CurrentTenantResolver(IHttpContextAccessor httpContextAccessor) : ICurrentTenantResolver
    {
        // 同一请求的 GraphQL 字段可并行执行. 只解析一次请求参数, 身份仍以认证完成后的声明为准.
        private readonly Lazy<string> _selection = new(() => ReadSelection(httpContextAccessor.HttpContext?.Request));

        /// <inheritdoc />
        public string? Resolve()
        {
            var identity = httpContextAccessor.HttpContext?.User.Identity;
            if (identity?.IsAuthenticated == true && identity.FindUserId() != GeexConstants.SuperAdminId)
                return identity.FindTenantCode() ?? "";

            return _selection.Value;
        }

        private static string ReadSelection(HttpRequest? request)
        {
            if (request == null) return "";
            if (request.Query.TryGetValue("__tenant", out var query)) return query.ToString();
            if (request.Headers.TryGetValue("__tenant", out var header)) return header.ToString();
            return request.Cookies["__tenant"] ?? "";
        }
    }
}
