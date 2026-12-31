using Geex.Storage;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Geex.Extensions.Payments.Core.Entities;

public partial class Payment
{
    [BsonElement, BsonIgnoreIfNull] internal PaymentDispatch? Dispatch { get; set; }
    [BsonElement, BsonIgnoreIfNull] internal PaymentCancellation? Cancellation { get; private set; }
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

    public class PaymentInterfaceConfig : GqlConfig.Interface<IPayment>
    {
        protected override void Configure(IInterfaceTypeDescriptor<IPayment> descriptor)
        {
            descriptor.BindFieldsImplicitly();
            descriptor.Field("managedByOrder").Type<NonNullType<BooleanType>>();
            base.Configure(descriptor);
        }
    }

    public class PaymentGqlConfig : GqlConfig.Object<Payment>
    {
        protected override void Configure(IObjectTypeDescriptor<Payment> descriptor)
        {
            descriptor.Implements<InterfaceType<IPayment>>();
            descriptor.BindFieldsImplicitly();
            descriptor.Field(x => x.Revision).Type<NonNullType<StringType>>()
                .Resolve(context => context.Parent<Payment>().Revision ?? "");
            descriptor.Field("managedByOrder").Type<NonNullType<BooleanType>>().Resolve(async context =>
            {
                var id = context.Parent<Payment>().BusinessOrderId;
                if (string.IsNullOrWhiteSpace(id)) return false;
                var work = context.Service<IUnitOfWork>();
                var loader = context.BatchDataLoader<string, bool>((ids, cancellation) =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    var orders = PaymentOrders.Find(work, ids);
                    return Task.FromResult<IReadOnlyDictionary<string, bool>>(ids.ToDictionary(key => key, orders.ContainsKey));
                }, "Payment.managedByOrder");
                return await loader.LoadAsync(id, context.RequestAborted);
            });
        }
    }
}
