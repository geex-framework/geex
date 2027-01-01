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
        public OrgDataFilter(ICurrentUser currentUser, LazyService<ICurrentTenant> tenant)
            : base(PredicateBuilder.New<IOrgFilteredEntity>(entity =>
                currentUser.UserId == GeexConstants.SuperAdminId || entity.OrgCode == null ||
                (currentUser.GetOrgCodes() ?? System.Array.Empty<string>()).Contains(entity.OrgCode)), null)
        {
        }
    }
}
