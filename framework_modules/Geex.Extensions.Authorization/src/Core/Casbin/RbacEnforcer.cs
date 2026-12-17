using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

using MoreLinq;

using NetCasbin;
using NetCasbin.Abstractions;
using NetCasbin.Model;

namespace Geex.Extensions.Authorization.Core.Casbin
{
    public class FieldsSelectFunc : AbstractFunction
    {
        public FieldsSelectFunc()
          : base("fieldMatch")
        {
        }
        private static readonly Regex fieldMatchRegex = new Regex(@"(?<!\w)_(?!\w)");


        protected override Delegate GetFunc() => new Func<string, string, bool>((r, p) =>
            (r.IsNullOrEmpty() && p == "_") || p == r);
    }
    public class RbacEnforcer : IRbacEnforcer
    {
        private readonly ILogger<RbacEnforcer> _logger;
        private sealed record Snapshot(Enforcer Engine, IReadOnlySet<string> Disabled);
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
            // 全局策略快照保留成员关系. 停用只影响权限继承, 管理端仍可查看成员和已分配的授权.
            HashSet<string> disabled = [];
            if (DB.InterfaceCache.ContainsKey(typeof(IAuthRole)))
            {
                using var scope = _scopes.CreateScope();
                var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                using var _ = work.DbContext.DisableAllDataFilters();
                disabled = work.Query<IAuthRole>().Where(role => role.IsEnabled == false).Select(role => role.Id).ToHashSet();
            }
            var enforcer = new Enforcer(Model.CreateDefaultFromText(ModelText), _adapter);
            enforcer.EnableCache(true);
            enforcer.EnableAutoSave(true);
            enforcer.AddFunction("fieldMatch", new FieldsSelectFunc());
            enforcer.EnableAutoCleanEnforceCache(true);
            enforcer.AddFunction("roleEnabled", new Func<string, bool>(role => !disabled.Contains(role)));
            return new Snapshot(enforcer, disabled);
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
m = (p.sub == ""*"" || r.sub == p.sub || (g(r.sub, p.sub) && roleEnabled(p.sub))) && r.obj == p.obj && (p.fields == ""*"" || r.fields == p.fields)
";

        public bool Enforce(string sub, string mod, string obj, string fields = "")
        {
            if (sub == GeexConstants.SuperAdminId)
            {
                return true;
            }
            EnsureCurrentRoles(sub);
            return this._innerEnforcer.Enforce(sub, mod, obj, fields);
        }

        public async Task<bool> EnforceAsync(string sub, string mod, string obj, string fields = "")
        {
            return this.Enforce(sub, mod, obj, fields);
        }

        /// <inheritdoc />
        public async Task<bool> EnforceAsync(string sub, AppPermission permission)
        {
            return await this.EnforceAsync(sub, permission.Mod, permission.Obj, permission.Field);
        }

        /// <inheritdoc />
        public bool Enforce(string sub, AppPermission permission)
        {
            return this.Enforce(sub, permission.Mod, permission.Obj, permission.Field);
        }

        public async Task SetRoles(string sub, List<string> roles)
        {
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
            await this._innerEnforcer.DeletePermissionsForUserAsync(sub);

            foreach (var permission in permissions)
            {
                await this._innerEnforcer.AddPermissionForUserAsync(sub,
                permission.Split('_').Pad(3).Select(x => x ?? "_").ToList());
            }
        }

        /// <inheritdoc />
        public async Task<bool> AddRolesForUserAsync(string sub, IEnumerable<string> role)
        {
            return await this._innerEnforcer.AddRolesForUserAsync(sub, role);
        }

        /// <inheritdoc />
        public List<string> GetImplicitPermissionsForUser(string sub)
        {
            EnsureCurrentRoles(sub);
            var snapshot = _policy;
            return snapshot.Engine.GetImplicitPermissionsForUser(sub)
                .Where(rule => rule[0] == sub || !snapshot.Disabled.Contains(rule[0]))
                .Select(rule => string.Join("_", rule.Skip(1)).Trim('_')).Distinct().ToList();
        }

        public IReadOnlyDictionary<string, string[]> GetPermissionSources(string sub)
        {
            EnsureCurrentRoles(sub);
            var snapshot = _policy;
            var grants = snapshot.Engine.GetImplicitPermissionsForUser(sub).Concat(snapshot.Engine.GetPermissionsForUser("*"))
                .Where(rule => rule[0] == sub || !snapshot.Disabled.Contains(rule[0]))
                .ToLookup(rule => (rule[2], rule[3]), rule => rule[0]);
            // The matcher keys policies by object and field. A cached EnforceEx only returns its decision.
            return AppPermission.DynamicValues
                .Select(permission => (permission.Value, Sources: grants[(permission.Obj, permission.Field)]
                    .Concat(grants[(permission.Obj, "*")]).Distinct().ToArray()))
                .Where(item => item.Sources.Length != 0)
                .ToDictionary(item => item.Value, item => item.Sources);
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

        public void Reload()
        {
            _refresh.Wait();
            try
            {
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
