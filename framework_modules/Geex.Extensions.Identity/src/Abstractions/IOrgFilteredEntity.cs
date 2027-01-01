using MongoDB.Entities;

namespace Geex.Extensions.Identity;

/// <summary>
/// 组织范围内的实体. Identity 按 ITenantFilteredEntity 的租户归属在组织改码或移动返回前同步 OrgCode.
/// </summary>
public interface IOrgFilteredEntity : IEntityBase
{
    /// <summary>所属组织在当前租户内的编码. null 表示不限组织.</summary>
    string? OrgCode { get; set; }
}
