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
            if (userIdentifier is GeexConstants.SuperAdminId or GeexConstants.SuperAdminName)
            {
                // 查询构造时已附加租户过滤表达式. 仅在解析保留标识时切换上下文, 保留调用方的其他条件.
                using var host = tenant?.Change(string.Empty);
                return users.FirstOrDefault(x => x.Id == GeexConstants.SuperAdminId);
            }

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
