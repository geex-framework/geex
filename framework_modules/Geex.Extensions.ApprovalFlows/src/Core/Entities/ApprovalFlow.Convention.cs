using HotChocolate.Types;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Geex.Extensions.ApprovalFlows.Core.Entities;

public partial class ApprovalFlow
{
    public class ApprovalFlowBsonConfig : BsonConfig<ApprovalFlow>
    {
        /// <inheritdoc />
        protected override void Map(BsonClassMap<ApprovalFlow> map, BsonIndexConfig<ApprovalFlow> indexConfig)
        {
            map.AutoMap();
            indexConfig.MapEntityDefaultIndex();
            indexConfig.MapIndex(x => x.Descending(o => o.CreatorUserId));
            indexConfig.MapIndex(x => x.Ascending(o => o.TenantCode).Ascending(o => o.CreatorUserId)
                .Ascending(o => o.StartRequestNo), options =>
            {
                options.Unique = true;
                options.PartialFilterExpression = Builders<ApprovalFlow>.Filter.Exists(x => x.StartRequestNo);
            });
        }
    }

    public class ApprovalFlowGqlConfig : GqlConfig.Object<ApprovalFlow>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<ApprovalFlow> descriptor)
        {
            descriptor.ConfigEntity();
            // 仅输出编辑所需的版本, 避免隐式生成版本筛选和排序条件.
            descriptor.Field(x => x.Revision).Ignore(false);
            //descriptor.Field(x=>x.Nodes).Type<ListType<ObjectType<ApprovalFlowNode>>>();
            //descriptor.Field(x=>x.Stakeholders).Type<ListType<ObjectType<ApprovalFlowUserRef>>>();
            //descriptor.Implements<InterfaceType<IApprovalFlowDate>>();
            //descriptor.Field(x=>x.Nodes).Type<ListType<ObjectType<ApprovalFlowNode>>>();
            base.Configure(descriptor);
        }
    }
}
