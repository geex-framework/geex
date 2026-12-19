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
            return Task.FromResult<ISetting>(stored ?? Default(settingDefinition, settingScope ?? Global, key));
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
        private IEnumerable<Setting> EffectiveSettings(string? userId, string? tenantCode, SettingDefinition? definition = null)
        {
            var query = RegisteredSettings().Where(item =>
                item.Scope == Global && item.ScopedKey == null ||
                !string.IsNullOrEmpty(tenantCode) && item.Scope == Tenant && item.ScopedKey == tenantCode ||
                !string.IsNullOrEmpty(userId) && item.Scope == User && item.ScopedKey == userId);
            if (definition is not null) query = query.Where(item => item.Name == definition);

            return query.AsEnumerable()
                .Where(item => item.Name.ValidScopes.Contains(item.Scope))
                .OrderBy(item => item.Scope.Priority)
                .DistinctBy(item => item.Name);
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
                if (definition.DefaultValue == null || stored.Contains(definition)) continue;
                if (scope != null && !definition.ValidScopes.Contains(scope)) continue;
                result.Add(Default(definition, scope ?? Global, key));
            }
            return Task.FromResult(result);
        }

        private static Setting Default(SettingDefinition definition, SettingScopeEnumeration scope, string? key) =>
            new(definition, definition.DefaultValue?.DeepClone(), scope, key);

        private Setting? FindOverride(SettingDefinition definition, SettingScopeEnumeration scope, string? key) =>
            work.Query<Setting>().SingleOrDefault(item => item.Name == definition && item.Scope == scope && item.ScopedKey == key);

        Task<ISetting> ISettingService.SetAsync(SettingDefinition settingDefinition, SettingScopeEnumeration scope, string? scopedKey, JsonNode? value) =>
            SetAsync(settingDefinition, scope, scopedKey, value);

        public async Task<ISetting> SetAsync(SettingDefinition settingDefinition, SettingScopeEnumeration scope, string? scopedKey, JsonNode? value, CancellationToken cancellationToken = default)
        {
            var definition = SettingDefinitions.FirstOrDefault(item => item == settingDefinition);
            if (definition is null)
                throw new BusinessException(GeexExceptionType.NotFound, message: "setting name not exists.");
            if (!definition.ValidScopes.Contains(scope))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: $"scope [{scope}] is not valid for setting [{settingDefinition}].");

            scopedKey = await WriteScopeKey(scope, scopedKey, cancellationToken);
            await definition.ValidateAsync(value, work.ServiceProvider, cancellationToken);
            var setting = FindOverride(definition, scope, scopedKey);
            if (setting == null)
                return work.Attach(new Setting(definition, value, scope, scopedKey));

            setting.SetValue(value);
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
            if (scope != Tenant) return key;
            if (!string.IsNullOrEmpty(currentTenant))
            {
                if (!string.IsNullOrEmpty(key) && key != currentTenant)
                    throw new BusinessException(GeexExceptionType.ValidationFailed, message: "只能修改当前租户的设置.");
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

        public async Task<bool> RestoreTenantInheritanceAsync(SettingDefinition definition, string? tenantCode, CancellationToken cancellationToken = default)
        {
            if (!SupportsTenantInheritance(definition))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "该设置不支持继承全局值.");
            var key = await WriteScopeKey(Tenant, tenantCode, cancellationToken);
            if (FindOverride(definition, Tenant, key) is { } setting)
                await setting.DeleteAsync(cancellationToken);
            return true;
        }

        public bool CanRestoreTenantInheritance(SettingDefinition definition)
        {
            var key = tenant.Value?.Code;
            return !string.IsNullOrEmpty(key) && SupportsTenantInheritance(definition) &&
                   FindOverride(definition, Tenant, key) != null;
        }

        private static bool SupportsTenantInheritance(SettingDefinition definition) =>
            definition.ValidScopes.Contains(Global) && definition.ValidScopes.Contains(Tenant);
    }

    internal sealed class SettingRequestHandler(SettingHandler settings) :
        IRequestHandler<EditSettingRequest, ISetting>,
        IRequestHandler<GetSettingsRequest, IQueryable<ISetting>>,
        IRequestHandler<GetActiveSettingsRequest, List<ISetting>>
    {
        public Task<ISetting> Handle(EditSettingRequest request, CancellationToken cancellationToken)
        {
            if (!request.Value.HasValue)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请提供设置值, 显式传入 null 可清空允许为空的设置.");
            return settings.SetAsync(request.Name, request.Scope, request.ScopedKey, request.Value.Value, cancellationToken);
        }

        public async Task<List<ISetting>> Handle(GetActiveSettingsRequest request, CancellationToken cancellationToken) =>
            (await settings.GetActiveSettings()).Where(item => !item.Name.IsHiddenForClients).ToList();

        public async Task<IQueryable<ISetting>> Handle(GetSettingsRequest request, CancellationToken cancellationToken)
        {
            IEnumerable<ISetting> values = await (request.Scope switch
            {
                null => settings.GetActiveSettings(),
                var scope when scope == User => settings.GetUserSettings(),
                var scope when scope == Tenant => settings.GetTenantSettings(),
                var scope when scope == Global => settings.GetGlobalSettings(),
                _ => Task.FromResult(new List<ISetting>())
            });
            return values.Where(item => !item.Name.IsHiddenForClients)
                .WhereIf(!request.SettingDefinitions.IsNullOrEmpty(), item => request.SettingDefinitions!.Contains(item.Name))
                .WhereIf(!request.FilterByName.IsNullOrEmpty(), item => item.Name.Name.Contains(request.FilterByName!, StringComparison.InvariantCultureIgnoreCase))
                .AsQueryable();
        }
    }
}
