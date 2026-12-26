using MediatX;

namespace Geex.Extensions.Identity.Requests
{
    public record CopyRoleRequest : IRequest<IRole>
    {
        public required RevisionTarget Source { get; init; }
        public required string ToRoleCode { get; init; }
        public string? ToRoleName { get; init; }
        /// <summary>创建时省略. 覆盖时使用目标授权预览返回的版本.</summary>
        public string? TargetPermissionRevision { get; init; }
    }
}
