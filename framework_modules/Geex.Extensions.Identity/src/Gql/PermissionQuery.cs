using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization;
using Geex.Extensions.Authorization.Core;
using Geex.Extensions.Identity.Core;
using Geex.Gql.Types;
using Geex.MultiTenant;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Identity.Gql;

public sealed record PermissionRole(string Id, string Name);
public sealed record UserPermissionDetail(
    string Permission, bool Granted, bool Direct, bool SuperAdmin, List<PermissionRole> Roles);
public sealed record UserPermissionReview(string PermissionRevision, List<UserPermissionDetail> Items);
public sealed record PermissionAffectedUser(string Id, string Username, string[] Added, string[] Removed);
public sealed record RolePermissionChange(
    string[] Before, string[] Added, string[] Removed, int MemberCount, List<PermissionAffectedUser> AffectedUsers, string? PermissionRevision = null);
public sealed record RoleCopyReview(string? TargetId, string? TargetName, RolePermissionChange Permissions);

public sealed class PermissionQuery(IUnitOfWork uow, ICurrentUser currentUser, IRbacEnforcer enforcer)
    : QueryExtension<PermissionQuery>
{
    protected override void Configure(IObjectTypeDescriptor<PermissionQuery> descriptor)
    {
        descriptor.Field(x => x.UserPermissionDetails(default!)).Authorize(AuthorizationPermission.Authorize);
        descriptor.Field(x => x.RoleAssignablePermissions(default)).Authorize(AuthorizationPermission.Authorize);
        descriptor.Field(x => x.RolePermissionPreview(default, default!)).Authorize(AuthorizationPermission.Authorize);
        descriptor.Field(x => x.RoleCopyPreview(default!, default!)).Authorize(IdentityPermission.RolePermission.Copy);
        base.Configure(descriptor);
    }

    public UserPermissionReview UserPermissionDetails(string userId)
    {
        var user = uow.FindVisibleUser(currentUser, userId);
        var grants = enforcer.ReadUserGrants(user.Id);
        var direct = grants.Permissions.ToHashSet();
        var superAdmin = user.Id == GeexConstants.SuperAdminId;
        var sources = enforcer.GetPermissionSources(user.Id);
        var ids = sources.Values.SelectMany(x => x).Distinct().Where(x => x != user.Id).ToArray();
        var roles = uow.Query<IRole>().InTenant(user.TenantCode).Where(x => ids.Contains(x.Id))
            .ToList().ToDictionary(x => x.Id, x => new PermissionRole(x.Id, x.Name));

        var items = AppPermission.DynamicValues.OrderBy(x => x.Value).Select(permission =>
        {
            var owners = sources.GetValueOrDefault(permission.Value, []);
            var inherited = owners.Where(roles.ContainsKey).Select(id => roles[id]).OrderBy(role => role.Name).ToList();
            var assigned = direct.Contains(permission.Value);
            return new UserPermissionDetail(permission.Value, superAdmin || assigned || inherited.Count != 0,
                assigned, superAdmin, inherited);
        }).ToList();
        return new(grants.Revision, items);
    }

    private IRole? FindRole(string? id) => id == null ? null :
        uow.Query<IRole>().SingleOrDefault(x => x.Id == id)
        ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "角色不存在或不可访问.");

    private PermissionScope Scope(IRole? role) =>
        PermissionScope.ForTenant(uow, role == null ? uow.ServiceProvider.GetService<ICurrentTenant>()?.Code : role.TenantCode);

    public string[] RoleAssignablePermissions(string? roleId) => Scope(FindRole(roleId)).Available;

    public async Task<RoleCopyReview> RoleCopyPreview(RevisionTarget source, string toRoleCode)
    {
        var (from, target) = await RoleCopy.ResolveAsync(uow, source, toRoleCode);
        return new(target?.Id, target?.Name, Preview(target, from.Permissions.Order().ToArray()));
    }

    public RolePermissionChange RolePermissionPreview(string? roleId, List<AppPermission> allowedPermissions) =>
        Preview(FindRole(roleId), allowedPermissions.Select(x => x.Value).Distinct().Order().ToArray());

    private RolePermissionChange Preview(IRole? role, string[] after)
    {
        Scope(role).Require(after);
        if (role == null) return new([], after, [], 0, []);

        var grants = enforcer.ReadRoleGrants(role.Id);
        var before = grants.Permissions;
        var added = after.Except(before).ToArray();
        var removed = before.Except(after).ToArray();
        var members = enforcer.GetUsersForRole(role.Id);
        var users = uow.VisibleUsers(currentUser).InTenant(role.TenantCode).Where(x => members.Contains(x.Id))
            .Select(x => new { x.Id, x.Username }).ToList();
        List<PermissionAffectedUser> affected = [];
        if (!role.IsEnabled || added.Length == 0 && removed.Length == 0)
            return new(before, added, removed, users.Count, affected, grants.Revision);

        var sourcesByUser = enforcer.GetUserPermissionSources(
            users.Where(x => x.Id != GeexConstants.SuperAdminId).Select(x => x.Id).ToArray(), role.TenantCode);
        foreach (var user in users.OrderBy(x => x.Username))
        {
            if (!sourcesByUser.TryGetValue(user.Id, out var sources)) continue;
            var gained = added.Where(key => !sources.ContainsKey(key)).ToArray();
            var lost = removed.Where(key => sources.TryGetValue(key, out var owners)
                && owners.Length == 1 && owners[0] == role.Id).ToArray();
            if (gained.Length != 0 || lost.Length != 0)
                affected.Add(new(user.Id, user.Username, gained, lost));
        }
        return new(before, added, removed, users.Count, affected, grants.Revision);
    }
}
