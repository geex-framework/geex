using System.Linq;
using Geex.Extensions.Authentication;
using Geex.Extensions.MultiTenant.Api;
using Geex.MultiTenant;
using MongoDB.Entities.Interceptors;

namespace Geex.Extensions.Identity.Core
{
    /// <summary>
    /// 组织架构的资源授权过滤器
    /// </summary>
    public class OrgDataFilter : ExpressionDataFilter<IOrgFilteredEntity>
    {
        public OrgDataFilter(ICurrentUser currentUser, LazyService<ICurrentTenant> tenant, LegacyIdentityBehaviorOptions? legacy = null)
            : base(PredicateBuilder.New<IOrgFilteredEntity>(entity =>
                entity.OrgCode == null ||
                (legacy != null && legacy.Enabled && currentUser.UserId == GeexConstants.SuperAdminId) ||
                VisibleCodes(currentUser, tenant.Value, legacy != null && legacy.Enabled).Contains(entity.OrgCode)), null)
        {
        }

        private static string[] VisibleCodes(ICurrentUser user, ICurrentTenant? tenant, bool legacy)
        {
            var claimTenant = user.ClaimsIdentity?.FindTenantCode();
            if (legacy && string.IsNullOrEmpty(claimTenant)) return user.GetOrgCodes() ?? [];
            return (claimTenant ?? "") == (tenant?.Code ?? "") ? user.GetOrgCodes() ?? [] : [];
        }
    }
}
