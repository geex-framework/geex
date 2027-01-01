using System.Collections.Generic;
using System.Linq;
using Geex.Extensions.Authentication;
using MediatX;

namespace Geex.Extensions.Identity.Requests
{
    // pims 旧契约：恢复 IRequest<IUser>，由 UserHandler 的兼容处理器走 V11 Uow.Create 创建链。
    public sealed record CreateUserRequest : IRequest<IUser>
    {
        public string Username { get; set; }
        public bool IsEnable { get; set; } = true;
        public string? DeactivationDate { get; set; }
        public string? Email { get; set; }
        public List<string>? RoleIds { get; set; } = [];
        public List<OrganizationReference>? Organizations { get; set; } = [];

        /// <summary>pims 旧契约：直接写入组织编码字符串列表，不要求组织档案已存在。</summary>
        public List<string>? OrgCodes { get; set; }
        public string? AvatarFileId { get; set; }
        public List<UserClaim>? Claims { get; set; }
        public string? PhoneNumber { get; set; }
        /// <summary>客户端提交的密码哈希.</summary>
        public string? Password { get; set; }
        public string? Nickname { get; set; } = "";
    }
}
