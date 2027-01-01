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
            => work.RequireOrganizations(work.ServiceProvider.GetService<ICurrentTenant>()?.Code, [orgCode]).Single().MarkRevisionChanged();

        /// <summary>始终核对组织身份. 编辑时传入实体原有的组织编码, 仅新增归属需要与组织改码或删除竞争版本.</summary>
        public static void RequireOrganizationReference(this IUnitOfWork work, OrganizationReference selected, string? previousOrgCode = null)
        {
            var tenant = work.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            var org = work.RequireSelectedOrganizations(tenant, [selected]).Single();
            if (org.Code != previousOrgCode) org.MarkRevisionChanged();
        }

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
