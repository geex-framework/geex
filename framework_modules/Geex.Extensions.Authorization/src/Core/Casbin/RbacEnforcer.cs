using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authorization.Events;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.MultiTenant;
using MediatX;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using MongoDB.Entities;

namespace Geex.Extensions.Authorization.Core.Casbin;

public sealed class RbacEnforcer : IRbacEnforcer
{
    private readonly IUnitOfWork _uow;
    private readonly CasbinPolicyCache _cache;
    private readonly PolicyInvalidation _invalidation;
    private readonly Dictionary<(string Type, string Subject), CasbinRule[]> _pending = new();
    private readonly HashSet<(string Type, string Subject)> _changed = new();
    private readonly HashSet<(string User, string Role)> _removedMemberships = new();

    public RbacEnforcer(IUnitOfWork uow, CasbinPolicyCache cache, PolicyInvalidation invalidation)
    {
        _uow = uow;
        _cache = cache;
        _invalidation = invalidation;
        uow.DbContext.TransactionAborted += () =>
        {
            _pending.Clear();
            _changed.Clear();
            _removedMemberships.Clear();
        };
    }

    public bool Enforce(string sub, string mod, string obj, string fields = "") =>
        _cache.Enforce(sub, mod, obj, fields);

    public IReadOnlyDictionary<string, string[]> GetPermissionSources(string subject) =>
        _cache.GetPermissionSources(subject);

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> GetUserPermissionSources(
        IReadOnlyCollection<string> userIds, string? tenantCode)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, string[]>>();
        if (userIds.Count == 0) return result;
        // Preview the committed assignments, even if the caller is staging a role copy in its unit of work.
        using var services = _uow.ServiceProvider.CreateScope();
        var work = services.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var filters = work.DbContext.DisableAllDataFilters();
        var ids = userIds.Distinct().ToArray();
        var users = work.Query<IAuthUser>().InTenant(tenantCode).Where(user => ids.Contains(user.Id))
            .Select(user => user.Id).ToList();
        var memberships = CasbinMongoAdapter.LoadMemberships(users);
        var roleIds = memberships.SelectMany(group => group).Distinct().ToArray();
        var enabled = work.Query<IAuthRole>().InTenant(tenantCode).Where(role => roleIds.Contains(role.Id))
            .Select(role => new { role.Id, Enabled = (bool?)role.IsEnabled }).ToList()
            .Where(role => role.Enabled != false).Select(role => role.Id).ToHashSet();
        var subjects = users.Concat(enabled).ToArray();
        var scope = PermissionScope.ForTenant(work, tenantCode);
        var grants = work.DbContext.Collection<CasbinRule>()
            .Find(Builders<CasbinRule>.Filter.Eq(rule => rule.PType, "p") &
                  Builders<CasbinRule>.Filter.In(rule => rule.V0, subjects)).ToList()
            .GroupBy(rule => rule.V0).ToDictionary(group => group.Key, group => Expand(group, scope));
        foreach (var user in users)
        {
            var owners = memberships[user].Where(enabled.Contains).Prepend(user).Distinct();
            result[user] = owners.Where(grants.ContainsKey)
                .SelectMany(id => grants[id].Select(key => (key, id)))
                .GroupBy(item => item.key).ToDictionary(group => group.Key, group => group.Select(item => item.id).ToArray());
        }
        return result;
    }

    public void Reload() => _cache.Reload();

    public List<string> GetEnabledRolesForUser(string userId) => _cache.GetEnabledRolesForUser(userId);

    public List<string> GetRolesForUser(string userId) =>
        _pending.TryGetValue(("g", userId), out var rules)
            ? rules.Select(rule => rule.V1).ToList()
            : CasbinMongoAdapter.LoadMemberships([userId])[userId].Distinct().ToList();

    public List<string> GetUsersForRole(string roleId)
    {
        var users = CasbinMongoAdapter.LoadMembers(roleId).ToHashSet();
        foreach (var (key, roles) in _pending)
        {
            if (key.Type != "g") continue;
            if (roles.Any(role => role.V1 == roleId)) users.Add(key.Subject);
            else users.Remove(key.Subject);
        }
        return users.ToList();
    }

    public void RoleAvailabilityChanged(List<string> memberIds)
    {
        ReloadAfterSave();
        NotifyAfterSave();
        InvalidateSessionsAfterSave(memberIds);
    }

    // The callback key coalesces membership, grant and availability changes across explicit saves.
    private void NotifyAfterSave() => _uow.DbContext.AfterSave(_invalidation, _invalidation.PublishAsync);

    private void ReloadAfterSave() => _uow.DbContext.AfterSave(_cache, () =>
    {
        _cache.Reload();
        return Task.CompletedTask;
    });

    public void SetRoles(string userId, IEnumerable<string> roleIds)
    {
        PermissionSubject.Require(userId);
        var roles = roleIds.Distinct().ToList();
        roles.ForEach(PermissionSubject.Require);
        var user = RequireUser(userId);
        if (roles.Count != 0)
        {
            var legacyRoleScope = _uow.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true;
            var selected = (legacyRoleScope ? _uow.Query<IAuthRole>() : _uow.Query<IAuthRole>().InTenant(user.TenantCode))
                .Where(role => roles.Contains(role.Id)).ToList();
            var selectedIds = selected.Select(role => role.Id)
                .Concat(TrackedEntities<IAuthRole>()
                    .Where(role => (role.TenantCode ?? "") == (user.TenantCode ?? "") && roles.Contains(role.Id))
                    .Select(role => role.Id))
                .ToHashSet();
            if (!roles.ToHashSet().SetEquals(selectedIds)) throw InvalidTarget();
        }
        Stage("g", userId, roles.Select(role => new CasbinRule
        {
            PType = "g", V0 = userId, V1 = role
        }).ToArray());
        InvalidateSessionsAfterSave([userId]);
    }

    private void InvalidateSessionsAfterSave(List<string> userIds)
    {
        if (userIds.Count == 0) return;
        foreach (var session in _uow.Query<UserSession>().Where(x => userIds.Contains(x.UserId)).ToList())
            session.InvalidateAfterSave();
    }

    private IAuthRole RequireRole(string id)
    {
        PermissionSubject.Require(id);
        return _uow.Query<IAuthRole>().SingleOrDefault(x => x.Id == id)
            ?? TrackedEntities<IAuthRole>().FirstOrDefault(x => x.Id == id)
            ?? throw InvalidTarget();
    }

    private IAuthUser RequireUser(string id)
    {
        PermissionSubject.Require(id);
        if (id == GeexConstants.SuperAdminId && _uow.GetCurrentUser()?.IsSuperAdmin != true)
            throw InvalidTarget();
        // pims 兼容：init_admin 等“先创建后分配”的迁移场景下，用户尚在 Attach 未提交状态，
        // 查询库内快照找不到时回退到当前工作单元已跟踪实体（提交期仍有唯一约束与乐观锁兜底）。
        return _uow.Query<IAuthUser>().SingleOrDefault(x => x.Id == id)
            ?? TrackedEntities<IAuthUser>().FirstOrDefault(x => x.Id == id)
            ?? throw InvalidTarget();
    }

    private IEnumerable<T> TrackedEntities<T>() =>
        _uow.DbContext.MemoryDataCache.TypedCacheDictionary.Values
            .SelectMany(group => group.Values)
            .OfType<T>();

    private static BusinessException InvalidTarget() =>
        new(GeexExceptionType.ValidationFailed, message: "授权对象不存在或不可访问.");

    private IReadOnlyList<CasbinRule> DirectRules(string subject)
    {
        PermissionSubject.Require(subject);
        if (_pending.TryGetValue(("p", subject), out var rules)) return rules;
        var db = _uow.DbContext;
        return db.Collection<CasbinRule>().Find(db.Session, x => x.PType == "p" && x.V0 == subject).ToList();
    }

    private static List<string> Expand(IEnumerable<CasbinRule> rules, PermissionScope scope) =>
        PermissionSubject.Sources(rules.Select(rule => (rule.V0, new DirectGrant(rule.V1, rule.V2, rule.V3))),
            scope.Catalog).Keys.ToList();

    public List<string> GetRolePermissions(IAuthRole role) =>
        Expand(DirectRules(role.Id), PermissionScope.ForTenant(_uow, role.TenantCode));

    public DirectGrantSnapshot ReadRoleGrants(string roleId) => ReadGrants(RequireRole(roleId));
    public DirectGrantSnapshot ReadUserGrants(string userId) => ReadGrants(RequireUser(userId));

    private DirectGrantSnapshot ReadGrants<T>(T target, PermissionScope? scope = null, IReadOnlyList<CasbinRule>? rules = null)
        where T : ITenantFilteredEntity, IRevisioned
    {
        scope ??= PermissionScope.ForTenant(_uow, target.TenantCode);
        var before = Expand(rules ?? DirectRules(target.Id), scope).Order(StringComparer.Ordinal).ToArray();
        // Include the effective ceiling, not the tenant revision changed by unrelated grants.
        var basis = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Subject = target is IAuthRole ? AuthorizeTargetType.Role.Value : AuthorizeTargetType.User.Value,
            target.Id, target.Revision, target.TenantCode, Tenant = scope.Tenant?.Id,
            Available = scope.Available.Order(StringComparer.Ordinal), Before = before
        });
        return new(before, Convert.ToHexString(SHA256.HashData(basis)));
    }

    public void CopyRolePermissions(string sourceRoleId, string targetRoleId)
    {
        var source = RequireRole(sourceRoleId);
        var target = RequireRole(targetRoleId);
        if ((source.TenantCode ?? "") != (target.TenantCode ?? "")) throw InvalidTarget();

        var scope = PermissionScope.ForTenant(_uow, target.TenantCode);
        // 源或目标已暂存时只需读取另一方. 两边都来自数据库时合并为一次读取.
        var db = _uow.DbContext;
        var stored = _pending.ContainsKey(("p", source.Id)) || _pending.ContainsKey(("p", target.Id))
            ? null : db.Collection<CasbinRule>().Find(db.Session,
                x => x.PType == "p" && (x.V0 == source.Id || x.V0 == target.Id)).ToList();
        var rules = stored?.Where(rule => rule.V0 == source.Id).ToArray() ?? DirectRules(source.Id);
        var before = stored?.Where(rule => rule.V0 == target.Id).ToArray() ?? DirectRules(target.Id);
        // Tenant grants must remain concrete after a permission is revoked and later reopened.
        var keys = scope.Restricted ? Expand(rules, scope) : rules.Select(r => $"{r.V1}_{r.V2}_{r.V3}");
        var permissions = keys.Select(key => AppPermission.FromExistedValue(key, noException: true) ?? new AppPermission(key));
        SetPermissions(target, permissions, scope, before);
    }

    public void SetPermissions(AuthorizeRequest request)
    {
        if (request.AuthorizeTargetType == AuthorizeTargetType.Role)
            SetReviewedPermissions(RequireRole(request.Target), request);
        else if (request.AuthorizeTargetType == AuthorizeTargetType.User)
            SetReviewedPermissions(RequireUser(request.Target), request);
        else throw InvalidTarget();
    }

    private void SetReviewedPermissions<T>(T target, AuthorizeRequest request)
        where T : ITenantFilteredEntity, IRevisioned
    {
        var scope = PermissionScope.ForTenant(_uow, target.TenantCode);
        var before = DirectRules(target.Id);
        // pims 兼容：旧调用不传 PermissionRevision 时不做快照断言（提交期仍有乐观锁）；传入时才比对。
        if (!string.IsNullOrWhiteSpace(request.PermissionRevision) && request.PermissionRevision != ReadGrants(target, scope, before).Revision)
            throw new WriteConflictException(WriteConflictReason.RevisionChanged, "授权对象或可分配权限已变化, 请刷新后重新核对.", "allowedPermissions");
        SetPermissions(target, request.AllowedPermissions, scope, before);
    }

    private void SetPermissions<T>(T target, IEnumerable<AppPermission> grants, PermissionScope scope, IReadOnlyList<CasbinRule> before)
        where T : ITenantFilteredEntity, IRevisioned
    {
        var permissions = grants.DistinctBy(x => x.Value).ToArray();
        scope.Require(permissions.Select(x => x.Value));
        // 相同的展开结果仍可能来自不同的通配规则, 只有原始授权完全相同才可跳过.
        if (SameGrants(before, permissions)) return;
        scope.TrackWrite();
        // Even disjoint rule sets replace one subject's entire grant list.
        target.MarkRevisionChanged();
        Replace(target.Id, permissions);
        InvalidateSessionsAfterSave(target is IAuthRole ? GetUsersForRole(target.Id) : [target.Id]);
    }

    private static bool SameGrants(IReadOnlyList<CasbinRule> rules, AppPermission[] permissions) =>
        permissions.Length == rules.Count && rules.All(rule => rule.V4 == null && rule.V5 == null) &&
        permissions.Select(p => (p.Mod, p.Obj, p.Field)).ToHashSet()
            .SetEquals(rules.Select(r => (r.V1, r.V2, r.V3)));

    private void Replace(string subject, AppPermission[] permissions)
    {
        Stage("p", subject, permissions.Select(permission => new CasbinRule
        {
            PType = "p", V0 = subject, V1 = permission.Mod, V2 = permission.Obj,
            V3 = permission.Field
        }).ToArray());
        _uow.DbContext.DomainEvents.Enqueue(new PermissionChangedEvent(subject, permissions.Select(x => x.Value).ToArray()));
    }

    public async Task ApplyTenantLimit(ITenant tenant, string adminRoleId, IReadOnlyList<AppPermission> before,
        CancellationToken cancellationToken)
    {
        var work = _uow;
        const int batchSize = 1000;
        var targets = work.Query<IAuthRole>().InTenant(tenant.Code).ToDictionary(x => x.Id, x => (IRevisioned)x);
        if (!targets.ContainsKey(adminRoleId))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "租户管理员角色不可用.");
        var db = work.DbContext;
        var users = work.Query<IAuthUser>().InTenant(tenant.Code);
        // 跟踪查询会先挂接所有用户再投影. 只读取 ID, 同时保留本工作单元已挂接用户的当前归属.
        var userIds = users.AsNoTracking().Select(x => x.Id).ToHashSet();
        foreach (var user in db.MemoryDataCache[typeof(IAuthUser)].Values.OfType<IAuthUser>())
        {
            if (user.TenantCode == tenant.Code) userIds.Add(user.Id);
            else userIds.Remove(user.Id);
        }
        var direct = new Dictionary<string, CasbinRule[]>();
        var policies = Builders<CasbinRule>.Filter;
        foreach (var ids in targets.Keys.Concat(userIds).Chunk(batchSize))
        {
            var stored = await db.Collection<CasbinRule>()
                .Find(db.Session, policies.Eq(x => x.PType, "p") & policies.In(x => x.V0, ids))
                .ToListAsync(cancellationToken);
            foreach (var group in stored.GroupBy(x => x.V0)) direct[group.Key] = group.ToArray();
            foreach (var id in ids)
                if (_pending.TryGetValue(("p", id), out var pending)) direct[id] = pending;
        }

        var previous = before.Select(x => x.Value).ToHashSet();
        var allowed = TenantPermissions.Available(tenant);
        var retained = allowed.Where(p => previous.Contains(p.Value)).ToArray();
        var added = allowed.Where(p => !previous.Contains(p.Value)).ToArray();
        var changes = new Dictionary<string, AppPermission[]>();
        // Rewrite only direct policies. Expanding a field wildcard prevents revoked access from returning on reopen.
        foreach (var subject in direct.Keys.Append(adminRoleId).Distinct())
        {
            var rules = direct.GetValueOrDefault(subject, []);
            var grants = rules.Select(x => new DirectGrant(x.V1, x.V2, x.V3)).ToHashSet();
            var next = retained.Where(p => grants.Contains(new(p.Mod, p.Obj, p.Field)) ||
                grants.Contains(new(p.Mod, p.Obj, "*")));
            if (subject == adminRoleId) next = next.Concat(added);
            var permissions = next.ToArray();
            if (SameGrants(rules, permissions)) continue;
            changes.Add(subject, permissions);
        }
        foreach (var ids in changes.Keys.Except(targets.Keys).Chunk(batchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var changed = users.Where(x => Enumerable.Contains(ids, x.Id)).ToList();
            if (changed.Count != ids.Length) throw InvalidTarget();
            foreach (var user in changed) targets.Add(user.Id, user);
        }
        foreach (var (subject, permissions) in changes)
        {
            targets[subject].MarkRevisionChanged();
            Replace(subject, permissions);
        }
        foreach (var ids in userIds.Chunk(batchSize)) InvalidateSessionsAfterSave([.. ids]);
    }

    private void Stage(string type, string subject, CasbinRule[] rules)
    {
        var context = _uow.DbContext;
        var key = (type, subject);
        // A later event in the same save can supersede additions already attached by an earlier round.
        if (_pending.TryGetValue(key, out var previous))
            foreach (var rule in previous)
                if (rule.Id != null && rule.ModifiedOn == default) context.Detach(rule);

        _pending[key] = rules;
        context.RequireDomainEventSuccess = true;
        if (_changed.Count == 0) context.DomainEvents.Enqueue(new RoleAssignmentsChanged());
        _changed.Add(key);
    }

    internal async Task ApplyChanges(CancellationToken cancellationToken)
    {
        var context = _uow.DbContext;
        var subjects = _changed.Select(key => key.Subject).Distinct().ToList();
        // Read without tracking. Legacy policy rows can have a default ModifiedOn, which signals an insert.
        var stored = await context.Collection<CasbinRule>().Find(context.Session,
                rule => subjects.Contains(rule.V0) && (rule.PType == "g" || rule.PType == "p"))
            .ToListAsync(cancellationToken);
        var bySubject = stored.ToLookup(rule => (rule.PType, rule.V0));
        var policyChanged = false;
        var legacyScope = _uow.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true;
        foreach (var key in _changed)
        {
            var additions = _pending[key].ToDictionary(RuleKey);
            var removals = new List<CasbinRule>();
            foreach (var rule in bySubject[key])
                if (!additions.Remove(RuleKey(rule))) removals.Add(rule);
            if (additions.Count == 0 && removals.Count == 0) continue;
            policyChanged = true;

            // 本地角色集合即使恢复原值, 此时的策略差异也可能来自另一笔已提交的成员变更.
            if (key.Type == "g")
            {
                var user = context.MemoryDataCache.Get<IAuthUser>(key.Subject);
                user?.MarkRevisionChanged();
                // 预保存回调可在同一事务中恢复原关系. 只有新建的关系才需要与删角色竞争版本.
                foreach (var link in removals) _removedMemberships.Add((key.Subject, link.V1));
                foreach (var link in additions.Values)
                {
                    var role = context.MemoryDataCache.Get<IAuthRole>(link.V1)
                        ?? (legacyScope ? TrackedEntities<IAuthRole>().FirstOrDefault(x => x.Id == link.V1) : null);
                    if (user == null && legacyScope)
                        user = TrackedEntities<IAuthUser>().FirstOrDefault(x => x.Id == key.Subject);
                    if (user == null || role == null || (!legacyScope && (role.TenantCode ?? "") != (user.TenantCode ?? "")))
                        throw new WriteConflictException(WriteConflictReason.SelectionChanged, "成员关系已变化, 请重新选择.");
                    if (!_removedMemberships.Contains((key.Subject, link.V1))) role.MarkRevisionChanged();
                }
            }

            foreach (var rule in removals) await _uow.Attach(rule).DeleteAsync(cancellationToken);
            foreach (var rule in additions.Values) _uow.Attach(rule);
        }
        _changed.Clear();

        // Each explicit save can add subjects. Only the last saved snapshot belongs to this commit.
        var saved = _pending.Keys.ToArray();
        if (saved.Any(key => key.Type == "p")) ReloadAfterSave();
        context.AfterSave(this, () =>
        {
            _removedMemberships.Clear();
            foreach (var key in saved)
                if (!_changed.Contains(key)) _pending.Remove(key);
            return Task.CompletedTask;
        });
        if (policyChanged) NotifyAfterSave();
    }

    private static (string, string, string, string, string) RuleKey(CasbinRule rule) =>
        (rule.V1, rule.V2, rule.V3, rule.V4, rule.V5);
}

internal sealed record RoleAssignmentsChanged : IEvent;

internal sealed class RoleAssignmentsChangedHandler(RbacEnforcer enforcer)
    : IEventHandler<RoleAssignmentsChanged>
{
    public Task Handle(RoleAssignmentsChanged notification, CancellationToken cancellationToken) =>
        enforcer.ApplyChanges(cancellationToken);
}
