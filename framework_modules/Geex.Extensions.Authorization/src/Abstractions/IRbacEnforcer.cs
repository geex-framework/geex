using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authorization.Core;
using Geex.Extensions.Authorization.Core.Casbin;
using MongoDB.Driver;
using Geex.Extensions.Authorization.Requests;
using Geex.MultiTenant;
using MongoDB.Bson;
using MongoDB.Entities;

namespace Geex.Extensions.Authorization;

public sealed record DirectGrantSnapshot(string[] Permissions, string Revision);

/// <summary>Grant configuration follows the current unit of work. Access decisions use committed grants.</summary>
public interface IRbacEnforcer
{
    /// <summary>Reload this instance's committed policy and role memberships, preserving staged changes.</summary>
    void Reload();

    /// <summary>Direct assignments, including disabled roles and changes staged in this unit of work.</summary>
    List<string> GetRolesForUser(string userId);
    List<string> GetUsersForRole(string roleId);
    List<string> GetRolePermissions(IAuthRole role);
    DirectGrantSnapshot ReadRoleGrants(string roleId);
    DirectGrantSnapshot ReadUserGrants(string userId);
    void SetRoles(string userId, IEnumerable<string> roleIds);
    void SetPermissions(AuthorizeRequest request);
    void CopyRolePermissions(string sourceRoleId, string targetRoleId);
    void RoleAvailabilityChanged(List<string> memberIds);
    Task ApplyTenantLimit(ITenant tenant, string adminRoleId, IReadOnlyList<AppPermission> before,
        CancellationToken cancellationToken);

    /// <summary>Only committed, enabled roles may contribute claims.</summary>
    List<string> GetEnabledRolesForUser(string userId);
    IReadOnlyDictionary<string, string[]> GetPermissionSources(string subject);
    /// <summary>Committed sources for the visible users in one tenant's role preview.</summary>
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> GetUserPermissionSources(
        IReadOnlyCollection<string> userIds, string? tenantCode) =>
        userIds.Distinct().ToDictionary(id => id, GetPermissionSources);

    /// <summary>Committed, registered permission keys, with field wildcards expanded.</summary>
    List<string> GetPermissions(string subject) => subject == GeexConstants.SuperAdminId
        ? AppPermission.DynamicValues.Select(permission => permission.Value).ToList()
        : GetPermissionSources(subject).Keys.ToList();

    /// <summary>pims 兼容契约：用户直接权限与角色继承权限全集（已提交快照）。</summary>
    List<string> GetImplicitPermissionsForUser(string userId) => GetPermissions(userId);

    /// <summary>pims 兼容契约：为用户追加角色并立即写入存储、刷新缓存（不经当前工作单元暂存）。</summary>
    Task<bool> AddRolesForUserAsync(string userId, IEnumerable<string> roleIds)
    {
        var existing = CasbinMongoAdapter.LoadMemberships([userId])[userId].ToHashSet();
        var additions = roleIds.Where(roleId => PermissionSubject.IsConcrete(roleId) && existing.Add(roleId))
            .Select(roleId => NewRule("g", userId, roleId, "", "")).ToList();
        if (additions.Count > 0) DB.Collection<CasbinRule>().InsertMany(additions);
        Reload();
        return Task.FromResult(true);
    }

    /// <summary>pims 兼容契约：全量替换主体角色成员关系并立即写入存储、刷新缓存（不经当前工作单元暂存）。</summary>
    Task SetLegacyRolesAsync(string userId, IEnumerable<string> roleIds)
    {
        var roles = roleIds.Where(roleId => PermissionSubject.IsConcrete(roleId)).Distinct().ToList();
        var collection = DB.Collection<CasbinRule>();
        collection.DeleteMany(Builders<CasbinRule>.Filter.Eq(rule => rule.PType, "g") & Builders<CasbinRule>.Filter.Eq(rule => rule.V0, userId));
        if (roles.Count > 0) collection.InsertMany(roles.Select(roleId => NewRule("g", userId, roleId, "", "")).ToList());
        Reload();
        return Task.CompletedTask;
    }

    /// <summary>pims 兼容契约：全量替换主体直接权限并立即写入存储、刷新缓存（允许未建档主体直接授权）。</summary>
    Task SetPermissionsAsync(string userId, IEnumerable<string> permissions)
    {
        var rules = permissions.Distinct().Select(value =>
        {
            var permission = AppPermission.FromExistedValue(value, noException: true) ?? new AppPermission(value);
            return NewRule("p", userId, permission.Mod, permission.Obj, permission.Field);
        }).ToList();
        var collection = DB.Collection<CasbinRule>();
        collection.DeleteMany(Builders<CasbinRule>.Filter.Eq(rule => rule.PType, "p") & Builders<CasbinRule>.Filter.Eq(rule => rule.V0, userId));
        if (rules.Count > 0) collection.InsertMany(rules);
        Reload();
        return Task.CompletedTask;
    }

    private static CasbinRule NewRule(string type, string v0, string v1, string v2, string v3) => new()
    {
        Id = ObjectId.GenerateNewId().ToString(),
        CreatedOn = DateTimeOffset.UtcNow,
        ModifiedOn = DateTimeOffset.UtcNow,
        PType = type, V0 = v0, V1 = v1, V2 = v2, V3 = v3
    };

    bool Enforce(string sub, string mod, string obj, string fields = "");
    bool Enforce(string sub, AppPermission permission) => Enforce(sub, permission.Mod, permission.Obj, permission.Field);
    Task<bool> EnforceAsync(string sub, string mod, string obj, string fields = "") =>
        Task.FromResult(Enforce(sub, mod, obj, fields));
    Task<bool> EnforceAsync(string sub, AppPermission permission) => Task.FromResult(Enforce(sub, permission));
}
