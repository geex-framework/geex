using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Geex.Extensions.Settings
{
    /// <summary>
    /// Service for managing application settings
    /// </summary>
    public interface ISettingService
    {
        /// <summary>
        /// Sets a setting value
        /// </summary>
        /// <param name="settingDefinition">Setting definition</param>
        /// <param name="scope">Setting scope</param>
        /// <param name="scopedKey">User ID or tenant code for the selected scope.</param>
        /// <param name="value">Setting value</param>
        /// <param name="expectedRevision">Manual edits supply the target override revision. An empty string requires a first write.</param>
        /// <param name="cancellationToken">Cancellation for scope and value validation.</param>
        /// <returns>The tracked setting with its validated and normalized value.</returns>
        Task<ISetting> SetAsync(SettingDefinition settingDefinition, SettingScopeEnumeration scope, string? scopedKey, JsonNode? value,
            string? expectedRevision = null, CancellationToken cancellationToken = default);

        Task<bool> RestoreTenantInheritanceAsync(SettingDefinition definition, string? tenantCode,
            string? expectedRevision = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// Gets all active settings (user, tenant, and global)
        /// </summary>
        /// <returns>Collection of setting entities</returns>
        Task<List<ISetting>> GetActiveSettings();

        /// <summary>
        /// Gets all global settings
        /// </summary>
        /// <returns>List of global settings</returns>
        Task<List<ISetting>> GetGlobalSettings();

        /// <summary>
        /// Gets all tenant settings for current tenant
        /// </summary>
        /// <returns>List of tenant settings</returns>
        Task<List<ISetting>> GetTenantSettings();

        /// <summary>
        /// Gets all user settings for current user
        /// </summary>
        /// <returns>List of user settings</returns>
        Task<List<ISetting>> GetUserSettings();

        /// <summary>
        /// Resolves a setting, falling back to its definition default if no stored value applies.
        /// </summary>
        /// <param name="settingDefinition">Setting definition</param>
        /// <param name="settingScope">Start at this scope, or at the current user if omitted.</param>
        /// <param name="scopedKey">User ID or tenant code for the selected scope.</param>
        /// <returns>Effective setting</returns>
        Task<ISetting> GetSetting(SettingDefinition settingDefinition, SettingScopeEnumeration? settingScope = default, string? scopedKey = default);

        /// <summary>
        /// Gets all available setting definitions
        /// </summary>
        IReadOnlyList<SettingDefinition> SettingDefinitions { get; }
    }
}
