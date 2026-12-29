using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authorization.Requests;
using Geex.MultiTenant;

namespace Geex.Extensions.Authorization;

public sealed record DirectGrantSnapshot(string[] Permissions, string Revision);

/// <summary>Grant configuration follows the current unit of work. Access decisions use committed grants.</summary>
public interface IRbacEnforcer
{
    /// <summary>Reload this instance's committed policy and role memberships, preserving staged changes.</summary>
    void Reload();

    /// <summary>Direct assignments, including disabled roles and changes staged in this unit of work.</summary>
    List<string> GetRolesForUser(string userId);
    List<string> GetUsersForRole(string roleId);
    List<string> GetRolePermissions(IAuthRole role);
    DirectGrantSnapshot ReadRoleGrants(string roleId);
    DirectGrantSnapshot ReadUserGrants(string userId);
    void SetRoles(string userId, IEnumerable<string> roleIds);
    void SetPermissions(AuthorizeRequest request);
    void CopyRolePermissions(string sourceRoleId, string targetRoleId);
    void RoleAvailabilityChanged(List<string> memberIds);
    Task ApplyTenantLimit(ITenant tenant, string adminRoleId, IReadOnlyList<AppPermission> before,
        CancellationToken cancellationToken);

    /// <summary>Only committed, enabled roles may contribute claims.</summary>
    List<string> GetEnabledRolesForUser(string userId);
    IReadOnlyDictionary<string, string[]> GetPermissionSources(string subject);
    /// <summary>Committed sources for the visible users in one tenant's role preview.</summary>
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> GetUserPermissionSources(
        IReadOnlyCollection<string> userIds, string? tenantCode) =>
        userIds.Distinct().ToDictionary(id => id, GetPermissionSources);

    /// <summary>Committed, registered permission keys, with field wildcards expanded.</summary>
    List<string> GetPermissions(string subject) => subject == GeexConstants.SuperAdminId
        ? AppPermission.DynamicValues.Select(permission => permission.Value).ToList()
        : GetPermissionSources(subject).Keys.ToList();

    bool Enforce(string sub, string mod, string obj, string fields = "");
    bool Enforce(string sub, AppPermission permission) => Enforce(sub, permission.Mod, permission.Obj, permission.Field);
    Task<bool> EnforceAsync(string sub, string mod, string obj, string fields = "") =>
        Task.FromResult(Enforce(sub, mod, obj, fields));
    Task<bool> EnforceAsync(string sub, AppPermission permission) => Task.FromResult(Enforce(sub, permission));
}
