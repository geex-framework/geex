using System.Collections.Generic;
using Geex.Extensions.Authorization.Gql.Types;
using MediatX;

namespace Geex.Extensions.Authorization.Requests
{
    public record AuthorizeRequest : IRequest
    {
        public AuthorizeTargetType AuthorizeTargetType { get; set; }
        public List<AppPermission> AllowedPermissions { get; set; }
        /// <summary>pims 兼容：授权快照版本可选；旧调用省略时不做快照断言（提交期仍有乐观锁）。</summary>
        public string? PermissionRevision { get; set; }
        /// <summary>
        /// 授权目标:
        /// 用户or角色id
        /// </summary>
        public string Target { get; set; }
    }
}
