using Geex.MultiTenant;
using Geex.Storage;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Geex.Extensions.ApprovalFlows.Core.Entities;

/// <summary>流程配置：2026-12-31 起按租户隔离，唯一索引升级为 (TenantCode, Key, PreviousFlowId)——
/// 存量库需手动删除旧唯一索引 (Key, PreviousFlowId) 后由启动时建新索引（存量配置由数据回填归属 default 租户）</summary>
public class ApprovalFlowAssociation : Entity<ApprovalFlowAssociation>, ITenantFilteredEntity
{
    public string Key { get; set; } = "";
    public string FlowId { get; set; } = "";
    public string PreviousFlowId { get; set; } = "";
    public string? TenantCode { get; set; }

    public class Config : BsonConfig<ApprovalFlowAssociation>
    {
        protected override void Map(BsonClassMap<ApprovalFlowAssociation> map, BsonIndexConfig<ApprovalFlowAssociation> indexes)
        {
            map.AutoMap();
            indexes.MapIndex(x => x.Ascending(y => y.TenantCode).Ascending(y => y.Key).Ascending(y => y.PreviousFlowId), options => options.Unique = true);
        }
    }
}
