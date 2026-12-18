using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.MultiTenant;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

using MoreLinq;

using NetCasbin;
using NetCasbin.Model;

namespace Geex.Extensions.Authorization.Core.Casbin
{
    public class RbacEnforcer : IRbacEnforcer
    {
        private readonly ILogger<RbacEnforcer> _logger;
        private sealed record Snapshot(Enforcer Engine, IReadOnlySet<string> Disabled,
            IReadOnlyDictionary<string, string> TenantVersions);
        private volatile Snapshot _policy;
        private Enforcer _innerEnforcer => _policy.Engine;
        private readonly IServiceScopeFactory _scopes;
        private readonly SemaphoreSlim _refresh = new(1, 1);
        private volatile bool _reloadPending;
        private readonly CasbinMongoAdapter _adapter;
        private readonly ConcurrentDictionary<string, byte> _pendingRoleRefresh = new();

        public RbacEnforcer(CasbinMongoAdapter adapter, ILogger<RbacEnforcer> logger, IServiceScopeFactory scopes)
        {
            _scopes = scopes;
            _logger = logger;
            _adapter = adapter;
            _policy = CreateEnforcer();
        }

        private Snapshot CreateEnforcer()
        {
            // 停用只影响权限继承, 管理端仍可查看成员和已分配的授权.
            HashSet<string> disabled = [];
            Dictionary<string, string> tenantVersions = [];
            using (var scope = _scopes.CreateScope())
            {
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                using var _ = work.DbContext.DisableAllDataFilters();
                // Read versions first. A concurrent commit during the subsequent policy load will force a refresh.
                if (DB.InterfaceCache.ContainsKey(typeof(ITenant)))
                    tenantVersions = work.Query<ITenant>().Select(t => new { t.Code, t.Revision })
                        .ToDictionary(t => t.Code, t => t.Revision);
                if (DB.InterfaceCache.ContainsKey(typeof(IAuthRole)))
                    disabled = work.Query<IAuthRole>().Where(role => !role.IsEnabled).Select(role => role.Id).ToHashSet();
            }
            var enforcer = new Enforcer(Model.CreateDefaultFromText(ModelText), _adapter);
            enforcer.EnableCache(true);
            enforcer.EnableAutoSave(true);
            enforcer.EnableAutoCleanEnforceCache(true);
            enforcer.AddFunction("roleEnabled", new Func<string, bool>(role => !disabled.Contains(role)));
            return new Snapshot(enforcer, disabled, tenantVersions);
        }

        public Model Model => _innerEnforcer.GetModel();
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

        public bool Enforce(string sub, string mod, string obj, string fields = "")
        {
            if (sub == GeexConstants.SuperAdminId)
            {
                return true;
            }
            var (snapshot, scope) = CurrentPolicy(sub);
            return scope.Allows(mod, obj, fields) && snapshot.Engine.Enforce(sub, mod, obj, fields);
        }

        public Task<bool> EnforceAsync(string sub, string mod, string obj, string fields = "") =>
            Task.FromResult(Enforce(sub, mod, obj, fields));

        /// <inheritdoc />
        public Task<bool> EnforceAsync(string sub, AppPermission permission) =>
            EnforceAsync(sub, permission.Mod, permission.Obj, permission.Field);

        /// <inheritdoc />
        public bool Enforce(string sub, AppPermission permission)
        {
            return this.Enforce(sub, permission.Mod, permission.Obj, permission.Field);
        }

        private PermissionScope ReadScope(string subject)
        {
            using var scope = _scopes.CreateScope();
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var filters = work.DbContext.DisableAllDataFilters();
            return PermissionScope.ForSubject(work, subject);
        }

        private (Snapshot Policy, PermissionScope Scope) CurrentPolicy(string subject)
        {
            EnsureCurrentRoles(subject);
            var snapshot = _policy;
            var scope = ReadScope(subject);
            // A different host may have revoked and reopened the same key since our last policy load.
            if (scope.Tenant is { } tenant && snapshot.TenantVersions.GetValueOrDefault(tenant.Code) != tenant.Revision)
            {
                Reload(snapshot);
                snapshot = _policy;
            }
            return (snapshot, scope);
        }

        public async Task SetRoles(string sub, List<string> roles)
        {
            PermissionSubject.Require(sub);
            roles.ForEach(PermissionSubject.Require);
            await this._innerEnforcer.DeleteRolesForUserAsync(sub);

            foreach (var newRole in roles)
            {
                await this._innerEnforcer.AddRoleForUserAsync(sub, newRole);
            }
        }

        public async Task ReloadUserRoles(string sub)
        {
            await _refresh.WaitAsync();
            try
            {
                _pendingRoleRefresh[sub] = 0;
                var roles = await _adapter.GetRoleIdsAsync(sub);
                _innerEnforcer.EnableAutoSave(false);
                try { await SetRoles(sub, roles); }
                finally { _innerEnforcer.EnableAutoSave(true); }
                _pendingRoleRefresh.TryRemove(sub, out _);
            }
            finally { _refresh.Release(); }
        }

        private void EnsureCurrentRoles(string sub)
        {
            if (_reloadPending) Reload();
            if (_pendingRoleRefresh.ContainsKey(sub)) ReloadUserRoles(sub).GetAwaiter().GetResult();
        }

        public async Task SetPermissionsAsync(string sub, IEnumerable<string> permissions)
        {
            PermissionSubject.Require(sub);
            var keys = permissions.Distinct().ToList();
            ReadScope(sub).Require(keys);
            await this._innerEnforcer.DeletePermissionsForUserAsync(sub);

            foreach (var permission in keys)
            {
                await this._innerEnforcer.AddPermissionForUserAsync(sub,
                permission.Split('_').Pad(3).Select(x => x ?? "_").ToList());
            }
        }

        /// <inheritdoc />
        public async Task<bool> AddRolesForUserAsync(string sub, IEnumerable<string> role)
        {
            PermissionSubject.Require(sub);
            var roles = role.ToList();
            roles.ForEach(PermissionSubject.Require);
            return await _innerEnforcer.AddRolesForUserAsync(sub, roles);
        }

        /// <inheritdoc />
        public List<string> GetImplicitPermissionsForUser(string sub)
        {
            var (snapshot, scope) = CurrentPolicy(sub);
            var rules = snapshot.Engine.GetImplicitPermissionsForUser(sub)
                .Where(rule => rule[0] == sub || !snapshot.Disabled.Contains(rule[0]));
            return scope.Restricted
                ? PermissionSubject.Sources(rules.Select(rule => (rule[0], rule[2], rule[3])), scope).Keys.ToList()
                : rules.Select(rule => string.Join("_", rule.Skip(1)).Trim('_')).Distinct().ToList();
        }

        public IReadOnlyDictionary<string, string[]> GetPermissionSources(string sub)
        {
            var (snapshot, scope) = CurrentPolicy(sub);
            return PermissionSubject.Sources(snapshot.Engine.GetImplicitPermissionsForUser(sub)
                .Where(rule => rule[0] == sub || !snapshot.Disabled.Contains(rule[0]))
                .Select(rule => (rule[0], rule[2], rule[3])), scope);
        }

        /// <inheritdoc />
        public List<string> GetRolesForUser(string sub)
        {
            EnsureCurrentRoles(sub);
            var snapshot = _policy;
            return snapshot.Engine.GetRolesForUser(sub).Where(role => !snapshot.Disabled.Contains(role)).ToList();
        }

        /// <inheritdoc />
        public List<string> GetUsersForRole(string sub)
        {
            if (_reloadPending) Reload();
            return this._innerEnforcer.GetUsersForRole(sub);
        }

        /// <inheritdoc />
        public List<string> GetImplicitRolesForUser(string sub)
        {
            EnsureCurrentRoles(sub);
            var snapshot = _policy;
            return snapshot.Engine.GetImplicitRolesForUser(sub).Where(role => !snapshot.Disabled.Contains(role)).ToList();
        }

        public void Reload() => Reload(null);

        private void Reload(Snapshot? stale)
        {
            _refresh.Wait();
            try
            {
                if (stale != null && !ReferenceEquals(stale, _policy)) return;
                // The previous model stays usable until the committed snapshot is ready.
                if (_reloadPending) _logger.LogInformation("Retrying the committed permission refresh.");
                _policy = CreateEnforcer();
                _reloadPending = false;
            }
            catch
            {
                // Transaction callbacks log errors after commit. Retry before the next decision.
                _reloadPending = true;
                throw;
            }
            finally { _refresh.Release(); }
        }
    }
}
