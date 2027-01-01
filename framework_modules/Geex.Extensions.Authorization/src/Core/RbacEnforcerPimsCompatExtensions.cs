using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authorization.Core.Casbin;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;

namespace Geex.Extensions.Authorization;

/// <summary>
/// pims 兼容壳：V11 授权写入改为 AuthorizeRequest + PermissionRevision 复核后，
/// 旧迁移/初始化代码的 GetImplicitPermissionsForUser/SetPermissionsAsync 签名由本扩展承接，
/// 内部用当前授权快照完成 V11 复核（业务语义与旧“全量直写”一致，复核失败仍会抛写冲突）。
/// </summary>
public static class RbacEnforcerPimsCompatExtensions
{
    /// <summary>pims 旧签名：用户直接权限与角色继承权限全集。</summary>
    public static List<string> GetImplicitPermissionsForUser(this IRbacEnforcer enforcer, string userId)
        => enforcer.GetPermissions(userId);

    /// <summary>pims 旧签名：为用户追加角色（与既有角色取并集后写回）。</summary>
    public static Task<bool> AddRolesForUserAsync(this IRbacEnforcer enforcer, string userId, IEnumerable<string> roleIds)
    {
        enforcer.SetRoles(userId, enforcer.GetRolesForUser(userId).Union(roleIds).ToList());
        enforcer.Reload();
        return Task.FromResult(true);
    }

    /// <summary>pims 旧签名：按当前授权快照复核后全量写入用户直接权限。</summary>
    public static Task SetPermissionsAsync(this IRbacEnforcer enforcer, string userId, IEnumerable<string> permissionValues)
    {
        var snapshot = ((RbacEnforcer)enforcer).ReadUserGrants(userId);
        enforcer.SetPermissions(new AuthorizeRequest
        {
            Target = userId,
            AuthorizeTargetType = AuthorizeTargetType.User,
            AllowedPermissions = permissionValues
                .Select(x => AppPermission.FromExistedValue(x, noException: true) ?? new AppPermission(x))
                .ToList(),
            PermissionRevision = snapshot.Revision,
        });
        return Task.CompletedTask;
    }
}
