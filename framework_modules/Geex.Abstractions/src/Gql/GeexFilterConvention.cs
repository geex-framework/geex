using HotChocolate.Data;
using HotChocolate.Data.Filters;

namespace Geex.Gql;

public class GeexFilterConvention : FilterConvention
{
    protected override void Configure(IFilterConventionDescriptor descriptor)
    {
        descriptor.AddDefaults();
        descriptor.Provider(new GeexQueryableFilterProvider());
        descriptor.ArgumentName("filter");
    }
}
