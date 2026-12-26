using HotChocolate.Types;

namespace Geex.Extensions.Messaging.ClientNotification
{
    public class DataChangeClientNotify : ClientNotify
    {
        /// <inheritdoc />
        public DataChangeClientNotify(DataChangeType dataChangeType)
        {
            DataChangeType = dataChangeType;
        }

        public string EventId { get; init; } = System.Guid.NewGuid().ToString("N");
        public DataChangeType DataChangeType { get; set; }

        public class DataChangeClientNotifyGqlConfig : GqlConfig.Object<DataChangeClientNotify>
        {
            /// <inheritdoc />
            protected override void Configure(IObjectTypeDescriptor<DataChangeClientNotify> descriptor)
            {
                descriptor.Implements<ClientNotifyGqlConfig>();
                base.Configure(descriptor);
                // Application entity names are open-ended, including types declared outside Geex.
                descriptor.Field(x => x.DataChangeType).Type<NonNullType<StringType>>()
                    .Resolve(context => context.Parent<DataChangeClientNotify>().DataChangeType.Value);
            }
        }
    }

}
