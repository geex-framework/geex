using System.Collections.Generic;
using Geex.Extensions.Authorization.Gql.Types;
using MediatX;

namespace Geex.Extensions.Authorization.Requests
{
    public record AuthorizeRequest : IRequest
    {
        public AuthorizeTargetType AuthorizeTargetType { get; set; }
        public List<AppPermission> AllowedPermissions { get; set; }
        /// <summary>授权快照版本。GQL 契约非空；pims 直接 C# 调用省略时由处理器跳过快照比对。</summary>
        public string PermissionRevision { get; set; }
        /// <summary>
        /// 授权目标:
        /// 用户or角色id
        /// </summary>
        public string Target { get; set; }
    }
}
