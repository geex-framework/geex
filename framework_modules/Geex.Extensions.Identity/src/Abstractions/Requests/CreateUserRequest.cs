using System.Collections.Generic;
using Geex.Extensions.Authentication;

namespace Geex.Extensions.Identity.Requests
{
    public sealed record CreateUserRequest
    {
        public string Username { get; set; }
        public bool IsEnable { get; set; } = true;
        public string? DeactivationDate { get; set; }
        public string? Email { get; set; }
        public List<string>? RoleIds { get; set; } = [];
        public List<OrganizationReference>? Organizations { get; set; } = [];
        public string? AvatarFileId { get; set; }
        public List<UserClaim>? Claims { get; set; }
        public string? PhoneNumber { get; set; }
        /// <summary>客户端提交的密码哈希.</summary>
        public string? Password { get; set; }
        public string? Nickname { get; set; } = "";
    }
}
