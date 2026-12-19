using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Geex.Extensions.Authentication;
using Volo.Abp;

namespace Geex.Extensions.Identity
{
    public static class Extensions
    {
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
