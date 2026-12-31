using System.Linq;
using Geex.MultiTenant;
using MongoDB.Entities.Interceptors;

namespace Geex.Extensions.MultiTenant.Core
{
    public class TenantDataFilter : ExpressionDataFilter<ITenantFilteredEntity>
    {
        /// <inheritdoc />
        public TenantDataFilter(LazyService<ICurrentTenant> currentTenant)
            : base(PredicateBuilder.New<ITenantFilteredEntity>(entity =>
                string.IsNullOrEmpty(currentTenant.Value!.Code)
                    ? string.IsNullOrEmpty(entity.TenantCode)
                    : entity.TenantCode == currentTenant.Value!.Code)!, null)
        {
        }
    }
}
