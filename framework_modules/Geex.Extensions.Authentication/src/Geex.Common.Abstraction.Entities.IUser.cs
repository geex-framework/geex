using System.Linq;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Entities.Utilities;

namespace Geex.Extensions.Authentication
{
    public static class GeexCommonAbstractionEntitiesIUserExtensions
    {
        public static IAuthUser? MatchUserIdentifier(this IQueryable<IAuthUser> users, string userIdentifier)
        {
            if (string.IsNullOrWhiteSpace(userIdentifier)) return null;

            var db = (users.Provider as ICachedDbContextQueryProvider)?.DbContext;
            var tenant = db?.ServiceProvider?.GetService<ICurrentTenant>();
            // PIMS 宿主沿用全局过滤器的空宿主放行；Geex 宿主保留显式租户限定。
            if (!string.IsNullOrEmpty(tenant?.Code) ||
                db?.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled != true)
                users = users.InTenant(tenant?.Code);
            if (ObjectId.TryParse(userIdentifier, out var objectId))
            {
                var id = objectId.ToString();
                var byId = users.FirstOrDefault(x => x.Id == id);
                if (byId != null) return byId;
            }

            var byName = users.FirstOrDefault(x => x.Username == userIdentifier);
            if (byName != null) return byName;

            var contacts = users.Where(x => x.PhoneNumber == userIdentifier || x.Email == userIdentifier).Take(2).ToList();
            return contacts is [var user] ? user : null;
        }
    }
}
