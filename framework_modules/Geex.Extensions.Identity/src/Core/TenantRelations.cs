using System.Collections.Generic;
using System.Linq;
using Geex.MultiTenant;

namespace Geex.Extensions.Identity.Core;

internal static class TenantRelations
{
    // 宿主可同时读取多个租户, 关联关系仍以所属记录的租户为准.
    public static IQueryable<T> InTenant<T>(this IQueryable<T> query, string? tenantCode) where T : ITenantFilteredEntity
        => string.IsNullOrEmpty(tenantCode)
            ? query.Where(x => x.TenantCode == null || x.TenantCode == "")
            : query.Where(x => x.TenantCode == tenantCode);

    public static string? MemberTenant(this List<IUser> users)
    {
        var tenantCode = users.FirstOrDefault()?.TenantCode;
        if (users.Any(x => (x.TenantCode ?? "") != (tenantCode ?? "")))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择同一租户的用户.");
        return tenantCode;
    }

    public static List<string> RequireOrganizations(this IUnitOfWork uow, string? tenantCode, IEnumerable<string> references)
    {
        var codes = references.Distinct().ToList();
        if (codes.Count == 0) return codes;
        var found = uow.Query<IOrg>().InTenant(tenantCode).Where(o => codes.Contains(o.Code)).Select(o => o.Code).ToList();
        if (found.Count != codes.Count || found.Distinct().Count() != codes.Count)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分组织不存在/编码重复或不可访问, 请刷新后重试.");
        return codes;
    }

    public static List<string> RequireRoles(this IUnitOfWork uow, string? tenantCode, IEnumerable<string> references)
    {
        var ids = references.Distinct().ToList();
        if (ids.Count > 0 && uow.Query<IRole>().InTenant(tenantCode).Where(x => ids.Contains(x.Id)).ToList().Count != ids.Count)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分角色不存在或不可访问, 请刷新后重试.");
        return ids;
    }
}
