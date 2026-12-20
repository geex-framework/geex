using MediatX;

namespace Geex.Extensions.Identity.Requests
{
    public record CopyRoleRequest : IRequest<IRole>
    {
        public string FromRoleCode { get; set; }
        public required string ToRoleCode { get; set; }
        public string? ToRoleName { get; set; }

        public static CopyRoleRequest New(string fromRoleCode, string toRoleCode, string? toRoleName = null)
        {
            return new CopyRoleRequest
            {
                FromRoleCode = fromRoleCode,
                ToRoleCode = toRoleCode,
                ToRoleName = toRoleName
            };
        }
    }
}
