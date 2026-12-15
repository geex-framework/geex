using HotChocolate.Types;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;

namespace Geex.Extensions.BackgroundJob;

[BsonDiscriminator(RootClass = true)]
public partial class JobState
{
    public class JobStateGqlConfig : GqlConfig.Object<JobState>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<JobState> descriptor)
        {
            descriptor.Field(x => x.ExecutionHistories)
                .UseOffsetPaging()
                .UseFiltering();
            base.Configure(descriptor);
        }
    }

    public class JobStateBsonConfig : BsonConfig<JobState>
    {
        /// <inheritdoc />
        protected override void Map(BsonClassMap<JobState> map, BsonIndexConfig<JobState> indexConfig)
        {
            map.AutoMap();
            indexConfig.MapEntityDefaultIndex();
        }
    }
}
