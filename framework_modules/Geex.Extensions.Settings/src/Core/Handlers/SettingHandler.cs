using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Geex.Extensions.Authentication;
using Geex.Extensions.Settings.Requests;
using Geex.MultiTenant;

using MediatX;
using MongoDB.Entities.Exceptions;

using Microsoft.Extensions.DependencyInjection;
using static Geex.Extensions.Settings.SettingScopeEnumeration;

namespace Geex.Extensions.Settings.Core.Handlers
{
    public class SettingHandler(IUnitOfWork work, ICurrentUser currentUser, LazyService<ICurrentTenant> tenant) : ISettingService
    {
        public IReadOnlyList<SettingDefinition> SettingDefinitions { get; } = SettingDefinition.List.ToArray();

        public Task<ISetting> GetSetting(SettingDefinition settingDefinition, SettingScopeEnumeration? settingScope = null, string? scopedKey = null)
        {
            var userId = currentUser.UserId;
            var tenantCode = tenant.Value?.Code;
            if (User == settingScope) userId = scopedKey ?? userId;
            else
            {
                if (settingScope is not null) userId = null;
                tenantCode = Global == settingScope ? null : scopedKey ?? tenantCode;
            }

            var stored = EffectiveSettings(userId, tenantCode, settingDefinition).FirstOrDefault();
            var key = User == settingScope ? userId : Tenant == settingScope ? tenantCode : null;
            return Task.FromResult<ISetting>(stored ?? Setting.FromDefault(settingDefinition, settingScope ?? Global, key));
        }

        public Task<List<ISetting>> GetActiveSettings() =>
            WithDefaults(EffectiveSettings(currentUser.UserId, tenant.Value?.Code), null, null);

        // A retired definition cannot be deserialized. Restrict the query before materializing stored values.
        private IQueryable<Setting> RegisteredSettings()
        {
            var definitions = SettingDefinitions.ToArray();
            return work.Query<Setting>().Where(item => definitions.Contains(item.Name));
        }

        // A single work-unit query includes tracked changes and respects pending deletes and the current transaction.
        private IEnumerable<Setting> Overrides(string? userId, string? tenantCode, SettingDefinition? definition = null)
        {
            var query = RegisteredSettings().Where(item =>
                item.Scope == Global && item.ScopedKey == null ||
                !string.IsNullOrEmpty(tenantCode) && item.Scope == Tenant && item.ScopedKey == tenantCode ||
                !string.IsNullOrEmpty(userId) && item.Scope == User && item.ScopedKey == userId);
            if (definition is not null) query = query.Where(item => item.Name == definition);

            return query.AsEnumerable()
                .Where(item => item.Name.ValidScopes.Contains(item.Scope))
                .OrderBy(item => item.Scope.Priority);
        }

        private IEnumerable<Setting> EffectiveSettings(string? userId, string? tenantCode, SettingDefinition? definition = null)
            => Overrides(userId, tenantCode, definition).DistinctBy(item => item.Name);

        internal async Task<IQueryable<ManagedSetting>> ManagementSettings(GetSettingsRequest request, CancellationToken token)
        {
            var tenantCode = tenant.Value?.Code;
            if (request.TenantCode != null)
            {
                if (string.IsNullOrWhiteSpace(request.TenantCode) || request.Scope != null && request.Scope != Tenant)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "代管设置须指定租户编码, 只支持租户作用域.");
                tenantCode = await ResolveTenantKey(request.TenantCode, token);
            }

            return ManagedRows(request, tenantCode).ToList().AsQueryable();
        }

        private IEnumerable<ManagedSetting> ManagedRows(GetSettingsRequest request, string? tenantCode)
        {
            var actor = request.TenantCode == null ? currentUser.UserId : null;
            var scope = request.Scope;
            var currentScope = string.IsNullOrEmpty(tenantCode) ? Global : Tenant;
            if (scope == Tenant && currentScope != Tenant || scope == User && string.IsNullOrEmpty(actor)) yield break;

            // 生效值与可写层可能不同. 从同一次读取确定两者, 也保留被个人值遮盖的租户覆盖.
            var rows = Overrides(actor, tenantCode).ToLookup(item => item.Name);
            foreach (var definition in SettingDefinitions.OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                if (definition.IsHiddenForClients || scope != null && !definition.ValidScopes.Contains(scope)) continue;
                if (request.TenantCode != null && !definition.ValidScopes.Contains(Tenant)) continue;
                if (request.SettingDefinitions is { Count: > 0 } names && !names.Contains(definition)) continue;
                if (!string.IsNullOrEmpty(request.FilterByName) &&
                    !definition.Name.Contains(request.FilterByName, StringComparison.InvariantCultureIgnoreCase)) continue;

                var candidates = rows[definition];
                var stored = candidates.FirstOrDefault(item => scope == null || item.Scope == scope);
                var targetScope = stored?.Scope == User ? User : currentScope;
                var targetKey = targetScope == User ? actor : targetScope == Tenant ? tenantCode : null;
                var writable = (scope == null || scope == targetScope) && definition.ValidScopes.Contains(targetScope);
                var value = stored == null ? definition.DefaultValue : stored.Value;
                var isSet = stored != null || value != null;
                if (!isSet && !writable) continue;

                var sourceScope = stored?.Scope ?? scope ?? (isSet ? Global : targetScope);
                var sourceKey = sourceScope == Global ? null : sourceScope == Tenant ? tenantCode : actor;
                var id = stored?.Id ?? $"{definition}@{sourceScope}{(string.IsNullOrEmpty(sourceKey) ? "" : "@" + sourceKey)}";
                var target = writable ? new SettingWriteTarget(targetScope, targetKey,
                    stored?.Scope == targetScope ? stored.OverrideRevision : "") : null;
                var restore = SupportsTenantInheritance(definition) && (scope == null || scope == Tenant)
                    ? candidates.FirstOrDefault(item => item.Scope == Tenant)?.OverrideRevision : null;
                yield return new ManagedSetting(id, definition, sourceScope, sourceKey, value, isSet, target, restore);
            }
        }

        public Task<List<ISetting>> GetGlobalSettings() => GetScopeSettings(Global, null);
        public Task<List<ISetting>> GetTenantSettings() => GetScopeSettings(Tenant, tenant.Value?.Code);
        public Task<List<ISetting>> GetUserSettings() => GetScopeSettings(User, currentUser.UserId);

        private Task<List<ISetting>> GetScopeSettings(SettingScopeEnumeration scope, string? key)
        {
            if (scope != Global && string.IsNullOrEmpty(key)) return Task.FromResult(new List<ISetting>());
            var rows = RegisteredSettings().Where(item => item.Scope == scope && item.ScopedKey == key);
            return WithDefaults(rows.AsEnumerable().Where(item => item.Name.ValidScopes.Contains(scope)), scope, key);
        }

        private Task<List<ISetting>> WithDefaults(IEnumerable<Setting> rows, SettingScopeEnumeration? scope, string? key)
        {
            var result = rows.Cast<ISetting>().ToList();
            var stored = result.Select(item => item.Name).ToHashSet();
            foreach (var definition in SettingDefinitions)
            {
                if (stored.Contains(definition)) continue;
                if (scope != null && !definition.ValidScopes.Contains(scope)) continue;
                if (definition.DefaultValue != null) result.Add(Setting.FromDefault(definition, scope ?? Global, key));
            }
            return Task.FromResult(result);
        }

        private Setting? FindOverride(SettingDefinition definition, SettingScopeEnumeration scope, string? key) =>
            work.Query<Setting>().SingleOrDefault(item => item.Name == definition && item.Scope == scope && item.ScopedKey == key);

        public async Task<ISetting> SetAsync(SettingDefinition settingDefinition, SettingScopeEnumeration scope, string? scopedKey, JsonNode? value,
            string? expectedRevision = null, CancellationToken cancellationToken = default)
        {
            var definition = SettingDefinitions.FirstOrDefault(item => item == settingDefinition);
            if (definition is null)
                throw new BusinessException(GeexExceptionType.NotFound, message: "setting name not exists.");
            if (!definition.ValidScopes.Contains(scope))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"scope [{scope}] is not valid for setting [{settingDefinition}].");

            scopedKey = await WriteScopeKey(scope, scopedKey, cancellationToken);
            var setting = FindOverride(definition, scope, scopedKey);
            RequireRevision(setting, expectedRevision);
            if (setting == null)
                return work.Attach(await Setting.CreateAsync(definition, scope, scopedKey, value, work.ServiceProvider, cancellationToken));

            await setting.SetValueAsync(value, work.ServiceProvider, cancellationToken);
            return setting;
        }

        private async Task<string?> WriteScopeKey(SettingScopeEnumeration scope, string? key, CancellationToken token)
        {
            var currentTenant = tenant.Value?.Code;
            if (scope == Global)
            {
                if (!string.IsNullOrEmpty(currentTenant))
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "cannot update global setting in tenant.");
                return null;
            }
            if (scope == User)
            {
                if (string.IsNullOrWhiteSpace(key))
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "个人设置必须指定用户 ID.");
                return key;
            }
            return scope == Tenant ? await ResolveTenantKey(key, token) : key;
        }

        private async Task<string> ResolveTenantKey(string? key, CancellationToken token)
        {
            var currentTenant = tenant.Value?.Code;
            if (!string.IsNullOrEmpty(currentTenant))
            {
                if (!string.IsNullOrEmpty(key) && key != currentTenant)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "只能管理当前租户的设置.");
                return currentTenant;
            }
            if (string.IsNullOrWhiteSpace(key))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "宿主代管租户设置时必须指定目标租户.");
            if (!currentUser.IsSuperAdmin && (string.IsNullOrEmpty(currentUser.UserId) ||
                !await work
                    .Request(new CheckSubjectPermissionRequest(currentUser.UserId, SettingsPermission.Edit), token)))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "需要设置编辑权限才能代管租户.");
            return key;
        }

        public async Task<bool> RestoreTenantInheritanceAsync(SettingDefinition definition, string? tenantCode,
            string? expectedRevision = null, CancellationToken cancellationToken = default)
        {
            if (!SupportsTenantInheritance(definition))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "该设置不支持继承全局值.");
            var key = await WriteScopeKey(Tenant, tenantCode, cancellationToken);
            var setting = FindOverride(definition, Tenant, key);
            RequireRevision(setting, expectedRevision);
            if (setting != null)
                await setting.DeleteAsync(cancellationToken);
            return true;
        }

        private static void RequireRevision(Setting? setting, string? expectedRevision)
        {
            if (expectedRevision != null && expectedRevision != (setting?.OverrideRevision ?? ""))
                throw new RevisionConflictException(typeof(Setting), setting?.Id ?? "", expectedRevision);
        }

        private static bool SupportsTenantInheritance(SettingDefinition definition) =>
            definition.ValidScopes.Contains(Global) && definition.ValidScopes.Contains(Tenant);

        /// <summary>pims 旧契约：当前租户存在可删除的租户级覆盖时允许恢复全局继承。</summary>
        public Task<bool> CanRestoreTenantInheritance(SettingDefinition definition)
        {
            var key = tenant.Value?.Code;
            return Task.FromResult(!string.IsNullOrEmpty(key) && SupportsTenantInheritance(definition) &&
                FindOverride(definition, SettingScopeEnumeration.Tenant, key) != null);
        }
    }

    internal sealed class SettingRequestHandler(SettingHandler settings) :
        IRequestHandler<EditSettingRequest, ISetting>,
        IRequestHandler<GetSettingsRequest, IQueryable<ManagedSetting>>,
        IRequestHandler<GetActiveSettingsRequest, List<ISetting>>
    {
        public Task<ISetting> Handle(EditSettingRequest request, CancellationToken cancellationToken)
        {
            if (!request.Value.HasValue)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请提供设置值, 显式传入 null 可清空允许为空的设置.");
            return settings.SetAsync(request.Name, request.Scope, request.ScopedKey, request.Value.Value, request.Revision, cancellationToken);
        }

        public async Task<List<ISetting>> Handle(GetActiveSettingsRequest request, CancellationToken cancellationToken) =>
            (await settings.GetActiveSettings()).Where(item => !item.Name.IsHiddenForClients).ToList();

        public Task<IQueryable<ManagedSetting>> Handle(GetSettingsRequest request, CancellationToken cancellationToken)
            => settings.ManagementSettings(request, cancellationToken);
    }
}
