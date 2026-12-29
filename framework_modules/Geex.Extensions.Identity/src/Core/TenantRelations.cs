using System;
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.MultiTenant;
using MongoDB.Entities.Interceptors;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.Identity.Core;

internal enum OrganizationSelection
{
    Assignment, Transfer
}

// 在保存阶段比较原值, 让页面/导入/后台任务共用角色和租户的确认依据.
internal interface ITenantImpactMember : ITenantFilteredEntity, ISaveIntercepted
{
    Task ISaveIntercepted.InterceptOnSave(IEntityBase originalValue)
    {
        var work = (IUnitOfWork)DbContext;
        var old = originalValue as ITenantFilteredEntity;
        var user = this as User;
        var changedRoles = user?.CheckRoleChanges(old as IUser);
        user?.CheckOrganizationChanges(old as IUser);
        if (old is null || old.TenantCode != TenantCode)
        {
            if (old != null) work.MarkTenantImpactChanged(old.TenantCode);
            work.MarkTenantImpactChanged(TenantCode);
        }
        else if (old is IUser before && this is IUser after && before.IsEnable != after.IsEnable)
            work.MarkTenantImpactChanged(TenantCode);
        else if (!string.IsNullOrEmpty(TenantCode) && changedRoles is { Count: > 0 })
            work.CheckLegacyMembership(TenantCode, changedRoles);
        return Task.CompletedTask;
    }
}

internal static class TenantRelations
{
    // 无跟踪副本也携带 DbContext. 在登记策略/会话/关联版本前, 必须确认实体本身会一起保存.
    internal static IUnitOfWork RequireTracked<T>(this T entity) where T : class, ITenantImpactMember
    {
        var context = entity.DbContext;
        var work = context?.ServiceProvider.GetRequiredService<IUnitOfWork>();
        if (work == null || !ReferenceEquals(work.DbContext, context) ||
            entity.Id == null || !ReferenceEquals(work.DbContext.MemoryDataCache.Get<T>(entity.Id), entity))
            throw new InvalidOperationException("请在当前工作单元中创建或跟踪要修改的实体.");
        return work;
    }

    private static ITenant? ImpactTenant(this IUnitOfWork work, string code)
    {
        var current = work.ServiceProvider.GetService<ICurrentTenant>();
        return current?.Code == code ? current.Detail : work.Query<ITenant>().FirstOrDefault(x => x.Code == code);
    }

    internal static void MarkTenantImpactChanged(this IUnitOfWork work, string? code)
    {
        if (!string.IsNullOrEmpty(code)) work.ImpactTenant(code)?.MarkRevisionChanged();
    }

    internal static void CheckLegacyMembership(this IUnitOfWork work, string code, HashSet<string> changed)
    {
        // 首次配置提交时同样写入租户. 只在预览包含的角色发生增减时与其竞争版本.
        if (work.ImpactTenant(code) is not { PermissionLimit: null } tenant) return;
        if (work.Query<Role>().InTenant(code).Any(r => changed.Contains(r.Id) &&
                (r.Code == Role.AdminCode || r.Code == Role.UserCode)))
            tenant.MarkRevisionChanged();
    }

    public static string? MemberTenant(this IReadOnlyCollection<IUser> users)
    {
        var tenantCode = users.FirstOrDefault()?.TenantCode;
        if (users.Any(x => (x.TenantCode ?? "") != (tenantCode ?? "")))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择同一租户的用户.");
        return tenantCode;
    }

    public static List<Org> RequireSelectedOrganizations(this IUnitOfWork uow, string? tenantCode,
        IEnumerable<OrganizationReference> references, OrganizationSelection purpose = OrganizationSelection.Assignment)
    {
        var expectedIds = new Dictionary<string, string>();
        foreach (var reference in references)
        {
            if (string.IsNullOrWhiteSpace(reference?.Id) || string.IsNullOrWhiteSpace(reference.Code))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择有效组织.");
            if (!expectedIds.TryAdd(reference.Code, reference.Id) && expectedIds[reference.Code] != reference.Id)
                throw SelectionChanged();
        }
        return RequireOrganizations(uow, tenantCode, expectedIds.Keys, purpose, expectedIds);
    }

    internal static WriteConflictException SelectionChanged() =>
        new(WriteConflictReason.SelectionChanged, "所选组织已变化, 请刷新后重新选择.", "organizations");

    public static List<Org> RequireOrganizations(this IUnitOfWork uow, string? tenantCode, IEnumerable<string> references)
        => RequireOrganizations(uow, tenantCode, references, OrganizationSelection.Assignment, null);

    private static List<Org> RequireOrganizations(IUnitOfWork uow, string? tenantCode, IEnumerable<string> references,
        OrganizationSelection purpose, IReadOnlyDictionary<string, string>? expectedIds)
    {
        var codes = references.Distinct().ToList();
        if (codes.Count == 0) return [];
        var organizations = uow.Query<Org>().InTenant(tenantCode);
        var found = organizations.Where(o => codes.Contains(o.Code)).ToList();
        var complete = found.Count == codes.Count && found.DistinctBy(o => o.Code).Count() == codes.Count;
        if (!complete)
        {
            if (purpose == OrganizationSelection.Transfer) throw SelectionChanged();
            if (expectedIds != null)
            {
                // 旧编码尚未复用时, 仅在本租户仍能找到原组织才认定选择已过期.
                var missingIds = codes.Except(found.Select(o => o.Code)).Select(code => expectedIds[code]).ToArray();
                if (missingIds.Length != 0 && organizations.Any(o => missingIds.Contains(o.Id)))
                    throw SelectionChanged();
            }
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分组织不存在/编码重复或不可访问, 请刷新后重试.");
        }
        if (expectedIds != null && found.Any(org => expectedIds[org.Code] != org.Id))
            throw SelectionChanged();
        var byCode = found.ToDictionary(org => org.Code);
        return codes.Select(code => byCode[code]).ToList();
    }

    public static IReadOnlyList<RevisionTarget> RequireRoles(this IUnitOfWork uow, string? tenantCode, IEnumerable<string> references)
    {
        var ids = references.Distinct().ToList();
        if (ids.Count == 0) return [];
        var roles = uow.Query<Role>().InTenant(tenantCode).Where(x => ids.Contains(x.Id)).ToDictionary(x => x.Id);
        if (roles.Count != ids.Count)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分角色不存在或不可访问, 请刷新后重试.");
        return ids.Select(id => new RevisionTarget(id, roles[id].Revision)).ToArray();
    }
}
