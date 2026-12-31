using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Geex.Extensions.ApprovalFlows.Core.Entities;

public partial class ApprovalFlowAssociation
{
    public class Config : BsonConfig<ApprovalFlowAssociation>
    {
        protected override void Map(BsonClassMap<ApprovalFlowAssociation> map, BsonIndexConfig<ApprovalFlowAssociation> indexes)
        {
            map.AutoMap();
            indexes.MapIndex(x => x.Ascending(y => y.TenantCode).Ascending(y => y.Key).Ascending(y => y.PreviousFlowId), options => options.Unique = true);
        }
    }
}
