using HotChocolate.Types;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

namespace Geex.Extensions.Messaging.Core.Entities;

public partial class Message
{
    // Only the message body can use these polymorphic types. Keep the driver's defaults for other object fields.
    private sealed class ContentSerializer : SerializerBase<IMessageContent>
    {
        private readonly ObjectSerializer _content = new(typeof(IMessageContent).IsAssignableFrom);

        public override IMessageContent Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
            => (IMessageContent)_content.Deserialize(context, args);

        public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, IMessageContent value)
            => _content.Serialize(context, args, value);
    }

    public class MessageBsonConfig : BsonConfig<Message>
    {
        protected override void Map(BsonClassMap<Message> map, BsonIndexConfig<Message> indexConfig)
        {
            map.Inherit<IMessage>();
            map.AutoMap();
            if (!BsonClassMap.IsClassMapRegistered(typeof(InteractContent))) BsonClassMap.RegisterClassMap<InteractContent>();
            if (!BsonClassMap.IsClassMapRegistered(typeof(ToDoContent))) BsonClassMap.RegisterClassMap<ToDoContent>();
            map.MapMember(x => x.Content).SetSerializer(new ContentSerializer());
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
