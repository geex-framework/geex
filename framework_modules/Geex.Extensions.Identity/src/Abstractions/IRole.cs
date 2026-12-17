using Geex.Extensions.Identity.Requests;
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Authorization;

namespace Geex.Extensions.Identity
{
    public interface IRole : IAuthRole
    {
        string Name { get; set; }
        string Code { get; set; }
        string? Description { get; set; }
        IQueryable<IUser> Users { get; }
        List<string> Permissions { get; }
        bool IsDefault { get; set; }
        bool IsStatic { get; set; }
        new bool IsEnabled { get; set; }

        /// <summary>
        ///     更新角色信息
        /// </summary>
        void UpdateRole(UpdateRoleRequest request);

        /// <summary>
        ///     复制角色权限
        /// </summary>
        /// <param name="fromRole">源角色</param>
        void CopyPermissionsFrom(IRole fromRole);
    }
}
