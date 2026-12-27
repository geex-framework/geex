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
    Assignment, TransferPreview, TransferConfirmation
}

// 在保存阶段比较原值, 让页面/导入/后台任务共用同一份租户确认依据.
internal interface ITenantImpactMember : ITenantFilteredEntity, ISaveIntercepted
{
    Task ISaveIntercepted.InterceptOnSave(IEntityBase originalValue)
    {
        var work = (IUnitOfWork)DbContext;
        var old = originalValue as ITenantFilteredEntity;
        if (old is null || old.TenantCode != TenantCode)
        {
            if (old != null) work.MarkTenantImpactChanged(old.TenantCode);
            work.MarkTenantImpactChanged(TenantCode);
        }
        else if (old is IUser before && this is IUser after)
        {
            if (before.IsEnable != after.IsEnable) work.MarkTenantImpactChanged(TenantCode);
            else if (!string.IsNullOrEmpty(TenantCode) && !before.RoleIds.SequenceEqual(after.RoleIds))
            {
                var changed = new HashSet<string>(before.RoleIds);
                changed.SymmetricExceptWith(after.RoleIds);
                if (changed.Count > 0) work.CheckLegacyMembership(TenantCode, changed);
            }
        }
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

    public static List<string> RequireSelectedOrganizations(this IUnitOfWork uow, string? tenantCode,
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

    private static WriteConflictException SelectionChanged() =>
        new(WriteConflictReason.SelectionChanged, "所选组织已变化, 请刷新后重新选择.", "organizations");

    public static List<string> RequireOrganizations(this IUnitOfWork uow, string? tenantCode, IEnumerable<string> references)
        => RequireOrganizations(uow, tenantCode, references, OrganizationSelection.Assignment, null);

    private static List<string> RequireOrganizations(IUnitOfWork uow, string? tenantCode, IEnumerable<string> references,
        OrganizationSelection purpose, IReadOnlyDictionary<string, string>? expectedIds)
    {
        var codes = references.Distinct().ToList();
        if (codes.Count == 0) return codes;
        var found = uow.Query<Org>().InTenant(tenantCode).Where(o => codes.Contains(o.Code)).ToList();
        var complete = found.Count == codes.Count && found.DistinctBy(o => o.Code).Count() == codes.Count;
        if (expectedIds != null && (complete
                ? found.Any(org => expectedIds[org.Code] != org.Id)
                : purpose != OrganizationSelection.Assignment))
            throw SelectionChanged();
        if (!complete)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分组织不存在/编码重复或不可访问, 请刷新后重试.");
        // 新成员不在改码时扫描到的旧成员中. 双方必须在同一个组织 ID 上竞争, 旧编码还可能被复用.
        if (purpose != OrganizationSelection.TransferPreview)
            foreach (var org in found) org.MarkRevisionChanged();
        return codes;
    }

    public static List<string> RequireRoles(this IUnitOfWork uow, string? tenantCode, IEnumerable<string> references)
    {
        var ids = references.Distinct().ToList();
        if (ids.Count == 0) return ids;
        var roles = uow.Query<Role>().InTenant(tenantCode).Where(x => ids.Contains(x.Id)).ToList();
        if (roles.Count != ids.Count)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "部分角色不存在或不可访问, 请刷新后重试.");
        // 删除角色时成员列表可能仍为空. 在同一事务内校验角色版本和成员写入.
        foreach (var role in roles) role.MarkRevisionChanged();
        return ids;
    }
}
