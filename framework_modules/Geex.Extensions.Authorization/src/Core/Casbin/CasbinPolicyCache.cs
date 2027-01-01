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

public sealed class CasbinPolicyCache(IServiceScopeFactory scopes)
{
    private sealed record RoleState(string Revision, bool Enabled, string? TenantCode);

    private sealed record Snapshot(Enforcer Engine, IReadOnlyDictionary<string, RoleState> Roles,
        IReadOnlyDictionary<string, string> TenantVersions, ILookup<string, DirectGrant> Grants);

    private sealed record SubjectPolicy(string Subject, HashSet<DirectGrant> Grants, Dictionary<string, RoleState> Roles)
    {
        public IEnumerable<string> Subjects => Roles.Keys.Prepend(Subject);

        public bool Matches(Snapshot snapshot) =>
            Grants.SetEquals(snapshot.Grants[Subject]) &&
            Roles.All(pair => pair.Value == snapshot.Roles.GetValueOrDefault(pair.Key));
    }

    private readonly Lock _gate = new();
    private Snapshot? _policy;

    internal void Invalidate()
    {
        lock (_gate) _policy = null;
    }

    private const string ModelText = @"
[request_definition]
r = sub, mod, obj, fields

[policy_definition]
p = sub, mod, obj, fields

[policy_effect]
e = some(where (p.eft == allow))

[matchers]
m = r.sub == p.sub && r.mod == p.mod && r.obj == p.obj && (p.fields == ""*"" || r.fields == p.fields)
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
        engine.EnableAutoSave(false);
        engine.EnableCache(true);
        return new Snapshot(engine, roles, versions, grants);
    }

    private static Dictionary<string, RoleState> ReadRoles(IUnitOfWork work, string[]? ids = null)
    {
        if (ids is { Length: 0 } || !DB.InterfaceCache.ContainsKey(typeof(IAuthRole))) return [];
        var roles = work.Query<IAuthRole>();
        if (ids != null) roles = roles.Where(role => ids.Contains(role.Id));
        // Older role documents omit IsEnabled and have the domain default of true.
        return roles.Select(role => new { role.Id, role.Revision, role.TenantCode, Enabled = (bool?)role.IsEnabled })
            .ToDictionary(role => role.Id, role => new RoleState(role.Revision, role.Enabled ?? true, role.TenantCode));
    }

    public void Reload()
    {
        lock (_gate)
        {
            _policy = null;
            _policy = Load();
        }
    }

    private (PermissionScope Scope, SubjectPolicy Subject) ReadScope(string subject)
    {
        using var scope = scopes.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var filters = work.DbContext.DisableAllDataFilters();
        var permissions = PermissionScope.ForSubject(work, subject);
        var (ids, grants) = CasbinMongoAdapter.LoadSubject(subject);
        // Only one hop from a real user is meaningful. Malformed legacy links must not
        // turn another user's grants or a role from a different tenant into claims.
        var legacy = work.ServiceProvider.GetService<LegacyIdentityBehaviorOptions>()?.Enabled == true;
        var roles = permissions.UserTenant is { } tenant
            ? ReadRoles(work, ids.ToArray()).Where(pair =>
                pair.Value.Enabled && (legacy || (pair.Value.TenantCode ?? "") == tenant)).ToDictionary()
            : new Dictionary<string, RoleState>();
        return (permissions, new SubjectPolicy(subject, grants, roles));
    }

    private Snapshot Current(SubjectPolicy subject, ITenant? tenant = null)
    {
        // Host grants and role availability can change without advancing a tenant revision.
        if (_policy != null && (tenant != null && _policy.TenantVersions.GetValueOrDefault(tenant.Code) != tenant.Revision ||
                                !subject.Matches(_policy)))
            _policy = null;
        return _policy ??= Load();
    }

    public bool Enforce(string subject, string mod, string obj, string field)
    {
        if (subject == GeexConstants.SuperAdminId) return true;
        var (scope, committed) = ReadScope(subject);
        lock (_gate)
        {
            var policy = Current(committed, scope.Tenant);
            bool Granted(string module) => committed.Subjects.Any(id => policy.Engine.Enforce(id, module, obj, field));
            // Schema-inferred requirements name the operation only. Resolve them against
            // the allowed catalog before matching a concrete module's grant.
            return mod == "*"
                ? scope.Catalog.Any(p => p.Obj == obj && p.Field == field && Granted(p.Mod))
                : scope.Allows($"{mod}_{obj}_{field}") && Granted(mod);
        }
    }

    public IReadOnlyDictionary<string, string[]> GetPermissionSources(string subject)
    {
        var (scope, committed) = ReadScope(subject);
        Snapshot policy;
        lock (_gate) policy = Current(committed, scope.Tenant);
        return PermissionSubject.Sources(
            committed.Subjects.SelectMany(id => policy.Grants[id].Select(grant => (id, grant))), scope.Catalog);
    }

    public List<string> GetEnabledRolesForUser(string user) => ReadScope(user).Subject.Roles.Keys.ToList();
}
