using Geex.Storage;
using HotChocolate.Types;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Geex.Extensions.Payments.Core.Entities;

public partial class Payment
{
    [BsonElement] private string? AuthCodeDigest { get; set; }
    [BsonElement] private string? PrepayTradeNo { get; set; }

    public class PaymentBsonConfig : BsonConfig<Payment>
    {
        protected override void Map(BsonClassMap<Payment> map, BsonIndexConfig<Payment> indexConfig)
        {
            map.Inherit<IPayment>();
            map.AutoMap();
            indexConfig.MapEntityDefaultIndex();
            indexConfig.MapIndex(x => x.Ascending(y => y.ClientSn), options => options.Unique = true);
            indexConfig.MapIndex(x => x.Ascending(y => y.TenantCode).Ascending(y => y.RequestNo), options =>
            {
                options.Unique = true;
                // 索引在迁移之前建立, 尚无请求号的旧单由迁移回填.
                options.PartialFilterExpression = Builders<Payment>.Filter.Exists(x => x.RequestNo);
            });
        }
    }

    public class PaymentGqlConfig : GqlConfig.Object<Payment>
    {
        protected override void Configure(IObjectTypeDescriptor<Payment> descriptor)
        {
            descriptor.Implements<InterfaceType<IPayment>>();
            descriptor.BindFieldsImplicitly();
            descriptor.Ignore(x => x.Revision);
            descriptor.ConfigEntity();
        }
    }
}
