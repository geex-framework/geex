using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authentication.Core.Utils;

namespace Geex.Extensions.Identity.Utils
{
    public class IdentitySubClaimsTransformation(IRbacEnforcer enforcer) : ISubClaimsTransformation
    {
        /// <inheritdoc />
        public async Task<ClaimsPrincipal> TransformAsync(IUser user, ClaimsPrincipal claimsPrincipal)
        {
            var claimsIdentity = claimsPrincipal.Identity as ClaimsIdentity;
            var ownedOrgCodes = user.OrgCodes ?? [];
            foreach (var ownedOrgCode in ownedOrgCodes)
            {
                if (!claimsIdentity.HasClaim(GeexClaimType.Org, ownedOrgCode))
                    claimsIdentity.AppendClaims(new Claim(GeexClaimType.Org, ownedOrgCode, valueType: "array"));
            }

            foreach (var role in enforcer.GetEnabledRolesForUser(user.Id))
            {
                if (!claimsIdentity.HasClaim(GeexClaimType.Role, role))
                    claimsIdentity.AppendClaims(new Claim(GeexClaimType.Role, role, valueType: "array"));
            }

            var provider = claimsIdentity.GetLoginProvider();
            if (provider != LoginProviderEnum.Local && provider != LoginProviderEnum.PersonalAccessToken)
            {
                var login = user.Logins
                    .FirstOrDefault(x => x.LoginProvider == provider);
                if (login?.LoginProviderClaims?.Count > 0)
                {
                    foreach (var claim in login.LoginProviderClaims)
                    {
                        if (!claimsIdentity.HasClaim(claim.ClaimType, claim.ClaimValue))
                            claimsIdentity.AppendClaims(new Claim(claim.ClaimType, claim.ClaimValue));
                    }
                }
            }

            return claimsPrincipal;
        }
        /// <inheritdoc />
        public async Task<ClaimsPrincipal> TransformAsync(IAuthUser user, ClaimsPrincipal claimsPrincipal)
        {
            if (user is IUser identityUser)
            {
                return await this.TransformAsync(identityUser, claimsPrincipal);
            }
            return claimsPrincipal;
        }
    }
}
