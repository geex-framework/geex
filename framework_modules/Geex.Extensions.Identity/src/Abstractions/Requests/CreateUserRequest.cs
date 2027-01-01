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

        /// <summary>pims 旧契约：仅传组织编码（空 Id 引用由 RequireSelectedOrganizations 按编码解析）。</summary>
        public List<string>? OrgCodes
        {
            get => Organizations?.Select(x => x.Code).ToList();
            set => Organizations = value?.Select(code => new OrganizationReference("", code)).ToList();
        }
        public string? AvatarFileId { get; set; }
        public List<UserClaim>? Claims { get; set; }
        public string? PhoneNumber { get; set; }
        /// <summary>客户端提交的密码哈希.</summary>
        public string? Password { get; set; }
        public string? Nickname { get; set; } = "";
    }
}
