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
            // pims 全局过滤器在宿主上下文（Code 为空）放行全部，登录不能再用显式 InTenant("") 把非空租户用户过滤掉；
            // 仅在租户上下文非空时按当前租户限定（与 TenantDataFilter 的租户严格相等口径一致）。
            if (!string.IsNullOrEmpty(tenant?.Code)) users = users.InTenant(tenant.Code);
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
