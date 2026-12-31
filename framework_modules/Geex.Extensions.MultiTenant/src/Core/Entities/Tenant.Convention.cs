using Geex.MultiTenant;
using Geex.Storage;
using HotChocolate.Types;
using MongoDB.Bson.Serialization;

namespace Geex.Extensions.MultiTenant.Core.Aggregates.Tenants
{
    public partial class Tenant
    {
        public class TenantBsonConfig : BsonConfig<Tenant>
        {
            protected override void Map(BsonClassMap<Tenant> map, BsonIndexConfig<Tenant> indexConfig)
            {
                map.Inherit<ITenant>();
                map.AutoMap();
                indexConfig.MapEntityDefaultIndex();
                indexConfig.MapIndex(builder => builder.Ascending(x => x.Code), options =>
                {
                    options.Background = true;
                    options.Sparse = true;
                    options.Unique = true;
                });
            }
        }
        public class TenantGqlConfig : GqlConfig.Object<Tenant>
        {
            /// <inheritdoc />
            protected override void Configure(IObjectTypeDescriptor<Tenant> descriptor)
            {
                descriptor.BindFieldsImplicitly();
                descriptor.Implements<InterfaceType<ITenant>>();
            }
        }
    }
}
