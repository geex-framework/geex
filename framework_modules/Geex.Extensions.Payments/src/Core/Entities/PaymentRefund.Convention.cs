using Geex.Storage;
using HotChocolate.Types;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Geex.Extensions.Payments.Core.Entities;

public partial class PaymentRefund
{
    [BsonElement, BsonIgnoreIfNull] internal PaymentDispatch? Dispatch { get; set; }
    [BsonElement, BsonIgnoreIfNull] private string? BusinessRequestId { get; set; }

    public class PaymentRefundBsonConfig : BsonConfig<PaymentRefund>
    {
        protected override void Map(BsonClassMap<PaymentRefund> map, BsonIndexConfig<PaymentRefund> indexConfig)
        {
            map.Inherit<IPaymentRefund>();
            map.AutoMap();
            indexConfig.MapEntityDefaultIndex();
            indexConfig.MapIndex(x => x.Ascending(y => y.TenantCode).Ascending(y => y.RefundRequestNo), options =>
            {
                options.Unique = true;
            });
        }
    }

    public class PaymentRefundGqlConfig : GqlConfig.Object<PaymentRefund>
    {
        protected override void Configure(IObjectTypeDescriptor<PaymentRefund> descriptor)
        {
            descriptor.Implements<InterfaceType<IPaymentRefund>>();
            descriptor.BindFieldsImplicitly();
            descriptor.Ignore(x => x.Revision);
            descriptor.ConfigEntity();
        }
    }
}
