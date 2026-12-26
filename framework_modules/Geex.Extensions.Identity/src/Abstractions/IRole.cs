using Geex.Extensions.Identity.Requests;
using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Authorization;

namespace Geex.Extensions.Identity
{
    public interface IRole : IAuthRole
    {
        new string Revision { get; }
        string Name { get; }
        string Code { get; }
        string? Description { get; set; }
        IQueryable<IUser> Users { get; }
        List<string> Permissions { get; }
        bool IsDefault { get; }
        bool IsStatic { get; }
        // GraphQL exposes only fields declared on this interface.
        new bool IsEnabled { get; }

        /// <summary>
        ///     更新角色信息
        /// </summary>
        void UpdateRole(UpdateRoleRequest request);

        void MakeDefault();
    }
}
