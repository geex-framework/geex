using System.Collections.Generic;
using System.Linq;
using Geex.MultiTenant;

namespace Geex.Extensions.Identity.Core;

internal interface IOrgReference
{
    bool ReferencesAny(string? tenantCode, string[] orgCodes);
    IEnumerable<IOrgFilteredEntity> LoadForRecode(string? tenantCode, string[] orgCodes);
}

internal sealed class TenantOrgReference<T>(IUnitOfWork work) : IOrgReference
    where T : class, IOrgFilteredEntity, ITenantFilteredEntity
{
    private IQueryable<T> Matching(string? tenantCode, string[] orgCodes) =>
        work.Query<T>().InTenant(tenantCode).Where(x => orgCodes.Contains(x.OrgCode!));

    public bool ReferencesAny(string? tenantCode, string[] orgCodes) =>
        Matching(tenantCode, orgCodes).Any();

    public IEnumerable<IOrgFilteredEntity> LoadForRecode(string? tenantCode, string[] orgCodes) =>
        Matching(tenantCode, orgCodes);
}

internal sealed class UnscopedOrgReference<T>(IUnitOfWork work) : IOrgReference
    where T : class, IOrgFilteredEntity
{
    public bool ReferencesAny(string? tenantCode, string[] orgCodes) =>
        work.Query<T>().Any(x => orgCodes.Contains(x.OrgCode!));

    public IEnumerable<IOrgFilteredEntity> LoadForRecode(string? tenantCode, string[] orgCodes)
    {
        if (ReferencesAny(tenantCode, orgCodes))
            throw new BusinessException(GeexExceptionType.ValidationFailed,
                message: $"无法确定 {typeof(T).Name} 的组织引用所属租户, 请先实现 {nameof(ITenantFilteredEntity)}.");
        return [];
    }
}
