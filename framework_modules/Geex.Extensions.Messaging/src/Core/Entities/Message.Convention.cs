using HotChocolate.Types;
using MongoDB.Bson.Serialization;

namespace Geex.Extensions.Messaging.Core.Entities;

public partial class Message
{
    public class MessageBsonConfig : BsonConfig<Message>
    {
        protected override void Map(BsonClassMap<Message> map, BsonIndexConfig<Message> indexConfig)
        {
            map.Inherit<IMessage>();
            map.AutoMap();
            BsonClassMap.RegisterClassMap<InteractContent>();
            BsonClassMap.RegisterClassMap<ToDoContent>();
        }
    }
    public class MessageGqlConfig : GqlConfig.Object<Message>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<Message> descriptor)
        {
            descriptor.BindFieldsImplicitly();
            descriptor.Implements<InterfaceType<IMessage>>();
        }
    }
}
