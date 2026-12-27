using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;
using NetCasbin;
using NetCasbin.Model;

namespace Geex.Extensions.Authorization.Core.Casbin;

internal sealed class CasbinPolicyCache(IServiceScopeFactory scopes)
{
    private sealed record RoleState(string Revision, bool Enabled);

    private sealed record Snapshot(Enforcer Engine, IReadOnlyDictionary<string, RoleState> Roles,
        IReadOnlyDictionary<string, string> TenantVersions, ILookup<string, DirectGrant> Grants)
    {
        public bool RoleEnabled(string id) => Roles.GetValueOrDefault(id)?.Enabled != false;
    }

    private sealed record SubjectPolicy(string Subject, HashSet<DirectGrant> Grants, HashSet<string> Ids,
        IReadOnlyDictionary<string, RoleState> Roles)
    {
        public bool Matches(Snapshot snapshot) =>
            Grants.SetEquals(snapshot.Grants[Subject]) &&
            Ids.SetEquals(snapshot.Engine.GetRolesForUser(Subject)) &&
            Ids.All(id => Roles.GetValueOrDefault(id) == snapshot.Roles.GetValueOrDefault(id));
    }

    private readonly Lock _gate = new();
    private Snapshot? _policy;

    private const string ModelText = @"
[request_definition]
r = sub, mod, obj, fields

[policy_definition]
p = sub, mod, obj, fields

[role_definition]
g = _, _
g2 = _, _

[policy_effect]
e = some(where (p.eft == allow))

[matchers]
m = (r.sub == p.sub || (g(r.sub, p.sub) && roleEnabled(p.sub))) && r.obj == p.obj && (p.fields == ""*"" || r.fields == p.fields)
";

    private Snapshot Load()
    {
        using var scope = scopes.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var filters = work.DbContext.DisableAllDataFilters();
        // Reading versions first makes a concurrent policy change detectable on the next decision.
        Dictionary<string, string> versions = DB.InterfaceCache.ContainsKey(typeof(ITenant))
            ? work.Query<ITenant>().Select(t => new { t.Code, t.Revision }).ToDictionary(t => t.Code, t => t.Revision)
            : [];
        var roles = ReadRoles(work);

        var model = Model.CreateDefaultFromText(ModelText);
        var grants = CasbinMongoAdapter.LoadPolicy(model);
        var engine = new Enforcer(model);
        engine.BuildRoleLinks();
        engine.EnableAutoSave(false);
        engine.EnableCache(true);
        var snapshot = new Snapshot(engine, roles, versions, grants);
        engine.AddFunction("roleEnabled", new Func<string, bool>(snapshot.RoleEnabled));
        return snapshot;
    }

    private static Dictionary<string, RoleState> ReadRoles(IUnitOfWork work, string[]? ids = null)
    {
        if (ids is { Length: 0 } || !DB.InterfaceCache.ContainsKey(typeof(IAuthRole))) return [];
        var roles = work.Query<IAuthRole>();
        if (ids != null) roles = roles.Where(role => ids.Contains(role.Id));
        // Older role documents omit IsEnabled and have the domain default of true.
        return roles.Select(role => new { role.Id, role.Revision, Enabled = (bool?)role.IsEnabled })
            .ToDictionary(role => role.Id, role => new RoleState(role.Revision, role.Enabled ?? true));
    }

    // Hide intermediate membership changes. If refresh fails, the next read retries a full load.
    public void Reload(IReadOnlyCollection<string>? users = null)
    {
        lock (_gate)
        {
            var previous = _policy;
            _policy = null;
            if (users == null || previous == null)
            {
                _policy = Load();
                return;
            }

            var memberships = CasbinMongoAdapter.LoadMemberships(users);
            foreach (var user in users)
            {
                previous.Engine.DeleteRolesForUser(user);
                foreach (var role in memberships[user]) previous.Engine.AddRoleForUser(user, role);
            }
            _policy = previous;
        }
    }

    private static SubjectPolicy ReadSubject(IUnitOfWork work, string subject)
    {
        var (ids, grants) = CasbinMongoAdapter.LoadSubject(subject);
        return new SubjectPolicy(subject, grants, ids, ReadRoles(work, ids.ToArray()));
    }

    private (PermissionScope Scope, SubjectPolicy Subject) ReadScope(string subject)
    {
        using var scope = scopes.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var filters = work.DbContext.DisableAllDataFilters();
        return (PermissionScope.ForSubject(work, subject), ReadSubject(work, subject));
    }

    private Snapshot Current(SubjectPolicy? subject = null, ITenant? tenant = null)
    {
        // Host grants and role availability can change without advancing a tenant revision.
        if (_policy != null && (tenant != null && _policy.TenantVersions.GetValueOrDefault(tenant.Code) != tenant.Revision ||
                                subject != null && !subject.Matches(_policy)))
            _policy = null;
        return _policy ??= Load();
    }

    public bool Enforce(string subject, string mod, string obj, string field)
    {
        if (subject == GeexConstants.SuperAdminId) return true;
        var (scope, committed) = ReadScope(subject);
        lock (_gate)
            return scope.Allows(mod, obj, field) && Current(committed, scope.Tenant).Engine.Enforce(subject, mod, obj, field);
    }

    public IReadOnlyDictionary<string, string[]> GetPermissionSources(string subject)
    {
        var (scope, committed) = ReadScope(subject);
        List<List<string>> rules;
        lock (_gate)
        {
            var policy = Current(committed, scope.Tenant);
            rules = policy.Engine.GetImplicitPermissionsForUser(subject)
                .Where(rule => rule[0] == subject || policy.RoleEnabled(rule[0])).ToList();
        }
        return PermissionSubject.Sources(rules.Select(rule => (rule[0], rule[2], rule[3])), scope);
    }

    public List<string> GetRolesForUser(string user, bool enabledOnly)
    {
        if (!enabledOnly)
        {
            lock (_gate) return Current().Engine.GetRolesForUser(user);
        }
        using var scope = scopes.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var filters = work.DbContext.DisableAllDataFilters();
        var committed = ReadSubject(work, user);
        lock (_gate)
        {
            var policy = Current(committed);
            return policy.Engine.GetRolesForUser(user).Where(policy.RoleEnabled).ToList();
        }
    }

    public List<string> GetUsersForRole(string role)
    {
        lock (_gate) return Current().Engine.GetUsersForRole(role);
    }
}
