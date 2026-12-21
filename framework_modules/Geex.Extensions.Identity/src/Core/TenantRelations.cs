using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Identity.Core.Entities;
using Geex.MultiTenant;
using MongoDB.Entities;

namespace Geex.Extensions.Identity.Core;

internal static class TenantRelations
{
    public static string? MemberTenant(this IReadOnlyCollection<IUser> users)
    {
        var tenantCode = users.FirstOrDefault()?.TenantCode;
        if (users.Any(x => (x.TenantCode ?? "") != (tenantCode ?? "")))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择同一租户的用户.");
        return tenantCode;
    }

    public static List<string> RequireOrganizations(this IUnitOfWork uow, string? tenantCode, IEnumerable<string> references,
        bool preview = false)
    {
        var codes = references.Distinct().ToList();
        if (codes.Count == 0) return codes;
        var found = uow.Query<Org>().InTenant(tenantCode).Where(o => codes.Contains(o.Code)).ToList();
        if (found.Count != codes.Count || found.DistinctBy(o => o.Code).Count() != codes.Count)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分组织不存在/编码重复或不可访问, 请刷新后重试.");
        // 新成员不在改码时扫描到的旧成员中. 双方必须在同一个组织 ID 上竞争, 旧编码还可能被复用.
        if (!preview)
            foreach (var org in found) org.MarkRevisionChanged();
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
