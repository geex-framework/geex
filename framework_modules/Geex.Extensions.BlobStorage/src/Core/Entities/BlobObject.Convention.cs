using System;
using HotChocolate.Types;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Geex.Extensions.BlobStorage.Core.Entities;

public partial class BlobObject
{
    public class BlobObjectBsonConfig : BsonConfig<BlobObject>
    {
        protected override void Map(BsonClassMap<BlobObject> map, BsonIndexConfig<BlobObject> indexConfig)
        {
            map.Inherit<IBlobObject>();
            map.AutoMap();
            indexConfig.MapEntityDefaultIndex();
            indexConfig.MapIndex(x => x.Hashed(y => y.Md5), options =>
            {
                options.Background = true;
            });
            indexConfig.MapIndex(x => x.Ascending(y => y.ExpireAt), options =>
            {
                options.ExpireAfter = TimeSpan.FromSeconds(0);
            });
        }
    }

    public class BlobObjectGqlConfig : GqlConfig.Object<BlobObject>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<BlobObject> descriptor)
        {
            descriptor.Implements<InterfaceType<IBlobObject>>();
            descriptor.BindFieldsImplicitly();
            descriptor.ConfigEntity();
        }
    }
}
