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
    private sealed record Snapshot(Enforcer Engine, IReadOnlySet<string> Disabled,
        IReadOnlyDictionary<string, string> TenantVersions);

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
        HashSet<string> disabled = DB.InterfaceCache.ContainsKey(typeof(IAuthRole))
            ? work.Query<IAuthRole>().Where(role => !role.IsEnabled).Select(role => role.Id).ToHashSet()
            : [];

        var model = Model.CreateDefaultFromText(ModelText);
        CasbinMongoAdapter.LoadPolicy(model);
        var engine = new Enforcer(model);
        engine.BuildRoleLinks();
        engine.EnableAutoSave(false);
        engine.EnableCache(true);
        engine.AddFunction("roleEnabled", new Func<string, bool>(role => !disabled.Contains(role)));
        return new Snapshot(engine, disabled, versions);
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

    private PermissionScope ReadScope(string subject)
    {
        using var scope = scopes.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var filters = work.DbContext.DisableAllDataFilters();
        return PermissionScope.ForSubject(work, subject);
    }

    private Snapshot Current(ITenant? tenant = null)
    {
        if (tenant != null && _policy?.TenantVersions.GetValueOrDefault(tenant.Code) != tenant.Revision)
            _policy = null;
        return _policy ??= Load();
    }

    public bool Enforce(string subject, string mod, string obj, string field)
    {
        if (subject == GeexConstants.SuperAdminId) return true;
        var scope = ReadScope(subject);
        lock (_gate)
            return scope.Allows(mod, obj, field) && Current(scope.Tenant).Engine.Enforce(subject, mod, obj, field);
    }

    public IReadOnlyDictionary<string, string[]> GetPermissionSources(string subject)
    {
        var scope = ReadScope(subject);
        List<List<string>> rules;
        lock (_gate)
        {
            var policy = Current(scope.Tenant);
            rules = policy.Engine.GetImplicitPermissionsForUser(subject)
                .Where(rule => rule[0] == subject || !policy.Disabled.Contains(rule[0])).ToList();
        }
        return PermissionSubject.Sources(rules.Select(rule => (rule[0], rule[2], rule[3])), scope);
    }

    public List<string> GetRolesForUser(string user, bool enabledOnly)
    {
        lock (_gate)
        {
            var policy = Current();
            var roles = policy.Engine.GetRolesForUser(user);
            return enabledOnly ? roles.Where(id => !policy.Disabled.Contains(id)).ToList() : roles;
        }
    }

    public List<string> GetUsersForRole(string role)
    {
        lock (_gate) return Current().Engine.GetUsersForRole(role);
    }
}
