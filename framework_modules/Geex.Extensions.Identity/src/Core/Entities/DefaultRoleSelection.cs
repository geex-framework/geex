using System;
using System.Linq;
using Geex.MultiTenant;
using Geex.Storage;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Extensions.Identity.Core.Entities;

/// <summary>Every change of the default, including the first selection, competes on one tenant key.</summary>
public sealed class DefaultRoleSelection : Entity<DefaultRoleSelection>, IRevisioned
{
    public string TenantCode { get; private set; }
    public string? RoleId { get; private set; }
    public string Revision { get; set => field = value ?? ""; } = "";

    private DefaultRoleSelection() { }

    internal DefaultRoleSelection(string tenant, string? roleId)
    {
        TenantCode = tenant;
        RoleId = roleId;
    }

    public static void MoveHostSelectionToTenant(IUnitOfWork work, string tenant)
    {
        var selection = work.Query<DefaultRoleSelection>().SingleOrDefault(x => x.TenantCode == "");
        if (selection != null) selection.TenantCode = tenant;
    }

    internal static string ReadRevision(IUnitOfWork work, string tenant) =>
        work.Query<DefaultRoleSelection>().SingleOrDefault(x => x.TenantCode == tenant)?.Revision ?? "";

    internal static Action? Prepare(IUnitOfWork work, Role role, bool selected, string? reviewed = null, string? newRoleTenant = null)
    {
        var tenant = newRoleTenant ?? role.TenantCode ?? "";
        var selection = work.Query<DefaultRoleSelection>().SingleOrDefault(x => x.TenantCode == tenant);
        if (reviewed != null && (selection?.Revision ?? "") != reviewed)
            throw new WriteConflictException(WriteConflictReason.RevisionChanged, "默认角色已变化, 请刷新后重试.");
        if (role.IsDefault == selected) return null;
        var previous = work.Query<Role>().InTenant(tenant).Where(x => x.IsDefault).ToList();
        if (previous.Count > 1)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "该租户存在多个默认角色, 请先核对存量数据.");
        var current = previous.SingleOrDefault();
        if (selection != null && selection.RoleId != current?.Id || !selected && current?.Id != role.Id)
            throw new WriteConflictException(WriteConflictReason.RevisionChanged, "默认角色已变化, 请刷新后重试.");

        // 新角色挂接后才有 ID. 授权通过后在已核对的跟踪实例上同时更新选择和列表标记.
        return () =>
        {
            var target = selection ?? work.Attach(new DefaultRoleSelection(tenant, current?.Id));
            target.RoleId = selected ? role.Id : null;
            if (current != null) current.IsDefault = false;
            role.IsDefault = selected;
        };
    }

    public sealed class Config : BsonConfig<DefaultRoleSelection>
    {
        protected override void Map(BsonClassMap<DefaultRoleSelection> map, BsonIndexConfig<DefaultRoleSelection> indexes)
        {
            map.AutoMap();
            indexes.MapEntityDefaultIndex();
            indexes.MapIndex(keys => keys.Ascending(x => x.TenantCode), options => options.Unique = true);
        }
    }
}
