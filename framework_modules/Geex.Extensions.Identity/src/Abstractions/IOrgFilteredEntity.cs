using MongoDB.Entities;

namespace Geex.Extensions.Identity;

/// <summary>
/// 组织范围内的实体. 组织改码时在原工作单元内同步所属组织.
/// </summary>
public interface IOrgFilteredEntity : IEntityBase
{
    /// <summary>所属组织在当前租户内的编码. null 表示不限组织.</summary>
    string? OrgCode { get; set; }
}
