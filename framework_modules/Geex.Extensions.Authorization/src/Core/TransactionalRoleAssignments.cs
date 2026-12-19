using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Core.Entities;
using Geex.Extensions.Authorization.Core.Casbin;
using Geex.Extensions.Authorization.Events;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.MultiTenant;
using MongoDB.Driver;

namespace Geex.Extensions.Authorization.Core;

public sealed class TransactionalRoleAssignments
{
    private readonly IUnitOfWork _uow;
    private readonly IRbacEnforcer _enforcer;
    private readonly Dictionary<(string Type, string Subject), CasbinRule[]> _pending = new();

    public TransactionalRoleAssignments(IUnitOfWork uow, IRbacEnforcer enforcer)
    {
        _uow = uow;
        _enforcer = enforcer;
        uow.DbContext.PersistingTransaction += Persist;
        uow.DbContext.TransactionAborted += _pending.Clear;
    }

    public void Set(string userId, IEnumerable<string> roles)
    {
        PermissionSubject.Require(userId);
        var roleIds = roles.Distinct().ToList();
        roleIds.ForEach(PermissionSubject.Require);
        _pending[("g", userId)] = roleIds.Select(role => new CasbinRule
        {
            PType = "g", V0 = userId, V1 = role, CreatedOn = DateTimeOffset.UtcNow
        }).ToArray();
        InvalidateSessionsAfterSave([userId]);
    }

    private void InvalidateSessionsAfterSave(List<string> userIds)
    {
        if (userIds.Count == 0) return;
        foreach (var session in _uow.Query<UserSession>().Where(x => userIds.Contains(x.UserId)).ToList())
            session.InvalidateAfterSave();
    }

    public void SetPermissions(AuthorizeRequest request)
    {
        var subject = request.Target;
        PermissionSubject.Require(subject);
        ITenantFilteredEntity? target = null;
        if (request.AuthorizeTargetType == AuthorizeTargetType.Role)
            target = _uow.Query<IAuthRole>().SingleOrDefault(x => x.Id == subject);
        else if (request.AuthorizeTargetType == AuthorizeTargetType.User &&
                 (subject != GeexConstants.SuperAdminId || _uow.GetCurrentUser()?.IsSuperAdmin == true))
            target = _uow.Query<IAuthUser>().SingleOrDefault(x => x.Id == subject);
        if (target == null)
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "授权对象不存在或不可访问.");

        var permissions = request.AllowedPermissions.DistinctBy(x => x.Value).ToArray();
        var scope = PermissionScope.ForTenant(_uow, target.TenantCode);
        scope.Require(permissions.Select(x => x.Value));
        scope.TrackWrite();
        Replace(subject, permissions);
        InvalidateSessionsAfterSave(request.AuthorizeTargetType == AuthorizeTargetType.Role
            ? _enforcer.GetUsersForRole(subject) : [subject]);
    }

    private void Replace(string subject, AppPermission[] permissions)
    {
        _pending[("p", subject)] = permissions.Select(permission => new CasbinRule
        {
            PType = "p", V0 = subject, V1 = permission.Mod, V2 = permission.Obj,
            V3 = permission.Field, CreatedOn = DateTimeOffset.UtcNow
        }).ToArray();
        _uow.DbContext.DomainEvents.Enqueue(new PermissionChangedEvent(subject, permissions.Select(x => x.Value).ToArray()));
    }

    public async Task ApplyTenantLimit(ITenant tenant, string adminRoleId, IReadOnlyList<AppPermission> before,
        CancellationToken cancellationToken)
    {
        var work = _uow;
        var roleIds = work.Query<IAuthRole>().InTenant(tenant.Code).Select(x => x.Id).ToHashSet();
        var users = work.Query<IAuthUser>().InTenant(tenant.Code).Select(x => x.Id).ToList();
        if (!roleIds.Contains(adminRoleId))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "租户管理员角色不可用.");
        var subjects = roleIds.Concat(users).ToList();
        var db = work.DbContext;
        var stored = await db.Collection<CasbinRule>()
            .Find(db.Session, x => x.PType == "p" && subjects.Contains(x.V0)).ToListAsync(cancellationToken);
        var direct = stored.GroupBy(x => x.V0).ToDictionary(group => group.Key, group => group.ToArray());
        foreach (var id in subjects)
            if (_pending.TryGetValue(("p", id), out var pending)) direct[id] = pending;

        var previous = before.Select(x => x.Value).ToHashSet();
        var allowed = TenantPermissions.Available(tenant);
        var retained = allowed.Where(p => previous.Contains(p.Value)).ToArray();
        var added = allowed.Where(p => !previous.Contains(p.Value)).ToArray();
        // Rewrite only direct policies. Expanding a field wildcard prevents revoked access from returning on reopen.
        foreach (var subject in direct.Keys.Append(adminRoleId).Distinct())
        {
            var rules = direct.GetValueOrDefault(subject, []);
            var grants = rules.Select(x => (x.V2, x.V3)).ToHashSet();
            var next = retained.Where(p => grants.Contains((p.Obj, p.Field)) || grants.Contains((p.Obj, "*")));
            if (subject == adminRoleId) next = next.Concat(added);
            var permissions = next.ToArray();
            if (permissions.Length == rules.Length &&
                permissions.Select(p => (p.Mod, p.Obj, p.Field)).ToHashSet()
                    .SetEquals(rules.Select(r => (r.V1, r.V2, r.V3)))) continue;
            Replace(subject, permissions);
        }
        InvalidateSessionsAfterSave(users);
    }

    public List<string> GetRolePermissions(string roleId) =>
        _pending.TryGetValue(("p", roleId), out var rules)
            ? PermissionSubject.Sources(rules.Select(x => (x.V0, x.V2, x.V3))).Keys.ToList()
            : _enforcer.GetPermissions(roleId);

    private async Task Persist(CancellationToken cancellationToken)
    {
        if (_pending.Count == 0) return;
        var context = _uow.DbContext;
        if (!context.Session.IsInTransaction)
            throw new InvalidOperationException("Role and permission assignments require a database transaction.");
        var snapshot = _pending.ToArray();
        var collection = context.Collection<CasbinRule>();
        foreach (var ((type, subject), rules) in snapshot)
        {
            await collection.DeleteManyAsync(context.Session,
                x => x.PType == type && x.V0 == subject, cancellationToken: cancellationToken);
            if (rules.Length != 0)
                await collection.InsertManyAsync(context.Session, rules, cancellationToken: cancellationToken);
        }
        context.AfterCommit(this, async () =>
        {
            _pending.Clear();
            if (snapshot.Any(x => x.Key.Type == "p"))
                _enforcer.Reload();
            else
                foreach (var entry in snapshot) await _enforcer.ReloadUserRoles(entry.Key.Subject);
        });
    }
}
