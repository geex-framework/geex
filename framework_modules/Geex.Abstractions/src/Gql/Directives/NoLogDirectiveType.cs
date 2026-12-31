using HotChocolate.Types;

namespace Geex.Gql.Directives
{
    public class NoLogDirectiveType
    {

        public class Config : GqlConfig.Directive<NoLogDirectiveType>
        {
            /// <inheritdoc />
            protected override void Configure(IDirectiveTypeDescriptor<NoLogDirectiveType> descriptor)
            {
                descriptor.Name("noLog");
                descriptor.Location(DirectiveLocation.Query | DirectiveLocation.Mutation | DirectiveLocation.Subscription);
                base.Configure(descriptor);
            }
        }
    }
}
