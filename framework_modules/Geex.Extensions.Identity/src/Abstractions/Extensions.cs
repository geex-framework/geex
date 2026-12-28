using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;
using Volo.Abp;

namespace Geex.Extensions.Identity
{
    public static class Extensions
    {
        /// <summary>创建或改变组织归属时, 将当前租户的组织身份纳入本次提交的版本检查.</summary>
        public static void RequireOrganizationReference(this IUnitOfWork work, string orgCode)
            => work.RequireOrganizations(work.ServiceProvider.GetRequiredService<ICurrentTenant>().Code, [orgCode]).Single().MarkRevisionChanged();

        /// <summary>核对用户选择时的组织身份, 防止旧编码在提交前被另一组织复用.</summary>
        public static void RequireOrganizationReference(this IUnitOfWork work, OrganizationReference selected)
            => work.RequireSelectedOrganizations(work.ServiceProvider.GetRequiredService<ICurrentTenant>().Code, [selected]).Single().MarkRevisionChanged();

        public static string[]? FindOrgCodes(this ClaimsPrincipal principal)
        {
            Check.NotNull(principal, nameof(principal));
            IEnumerable<Claim> claims = principal.Claims.Where((Func<Claim, bool>)(c => c.Type == GeexClaimType._Org));
            return claims?.Select(x => x.Value).ToArray();
        }

        public static string[]? GetOrgCodes(this ICurrentUser currentUser)
        {
            Check.NotNull(currentUser, nameof(currentUser));
            return currentUser.ClaimsIdentity?.Claims.Where(c => c.Type == GeexClaimType._Org)
                .Select(c => c.Value).ToArray() ?? [];
        }

        public static IUser? MatchUserIdentifier(this IQueryable<IUser> users, string userIdentifier)
            => (IUser?)GeexCommonAbstractionEntitiesIUserExtensions.MatchUserIdentifier(users, userIdentifier);
    }
}
