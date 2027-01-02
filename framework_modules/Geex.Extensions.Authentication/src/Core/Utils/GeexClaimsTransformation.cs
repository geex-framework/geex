using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

using Geex.Extensions.Authentication.Core.Entities;

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis.Extensions.Core;
using StackExchange.Redis.Extensions.Core.Abstractions;

namespace Geex.Extensions.Authentication.Core.Utils
{
    public class GeexClaimsTransformation : IClaimsTransformation
    {
        private readonly IEnumerable<ISubClaimsTransformation> _transformations;
        private readonly IUnitOfWork _uow;

        public GeexClaimsTransformation(
            IEnumerable<ISubClaimsTransformation> transformations,
            IUnitOfWork uow)
        {
            _transformations = transformations;
            _uow = uow;
        }

        public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            var userId = principal.FindUserId();
            if (userId.IsNullOrEmpty())
            {
                return principal;
            }

            var provider = principal.Identity is ClaimsIdentity identity
                ? identity.GetLoginProvider()
                : LoginProviderEnum.Local;
            var redis = _uow.ServiceProvider.GetRequiredService<IRedisDatabase>();
            var cached = await redis.GetNamedAsync<UserSession>(UserSession.GetCacheKey(userId, provider));
            var principalIdentity = principal.Identity as ClaimsIdentity;
            using var disableAllDataFilters = _uow.DbContext.DisableAllDataFilters();
            var user = _uow.Query<IAuthUser>().GetById(userId);
            if (user == null) return principal;
            if (cached?.SupplementaryClaims?.Count > 0 && cached.ClaimsUserModifiedOn == user.ModifiedOn &&
                cached.Matches(principalIdentity))
            {
                principalIdentity!.AppendClaims(cached.SupplementaryClaims
                    .Where(x => !principalIdentity.HasClaim(x.Type, x.Value))
                    .Select(x => new Claim(x.Type, x.Value)));
                return principal;
            }

            var supplementaryClaims = new List<Claim>();
            foreach (var transformation in _transformations)
            {
                var existingClaims = new HashSet<(string Type, string Value)>(
                    principal.Claims.Select(c => (c.Type, c.Value)));
                var claimsPrincipal = await transformation.TransformAsync(user, principal);
                foreach (var claim in claimsPrincipal.Claims)
                {
                    if (!existingClaims.Contains((claim.Type, claim.Value)))
                    {
                        supplementaryClaims.Add(claim);
                    }
                }
            }
            supplementaryClaims.Add(new GeexClaim(GeexClaimType.Provider, provider));
            var newClaims = supplementaryClaims
                .GroupBy(x => (x.Type, x.Value))
                .Select(g => g.First())
                .Where(x => !principalIdentity!.HasClaim(x.Type, x.Value))
                .ToList();
            principalIdentity!.AppendClaims(newClaims);

            var session = user.GetSessionFromDb(provider);
            if (session != null && session.Matches(principalIdentity))
            {
                await session.RefreshCacheAsync(
                    supplementaryClaims.Select(x => new SupplementaryClaim(x.Type, x.Value)).ToList(),
                    TimeSpan.FromMinutes(10));
            }

            return principal;
        }
    }
}
