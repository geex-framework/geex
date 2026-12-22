using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Geex.Gql.Types;
using Geex.Extensions.Messaging.Core;
using HotChocolate.Types;

namespace Geex.Extensions.Messaging.Gql
{
    public sealed class MessageQuery : QueryExtension<MessageQuery>
    {
        protected override void Configure(IObjectTypeDescriptor<MessageQuery> descriptor)
        {
            descriptor.Field(x => x.Messages())
            .UseOffsetPaging<ObjectType<Message>>()
            .UseFiltering<IMessage>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.MessageType);
                x.Field(y => y.Id);
                x.Field(y => y.FromUserId);
                x.Field(y => y.Severity);
                x.Field(y => y.Title);
                x.Field(y => y.CreatedOn);
            });
            descriptor.Field(x => x.UnreadMessages())
                .UseOffsetPaging<ObjectType<Message>>();
            descriptor.Field(x => x.ReadMessages())
                .UseOffsetPaging<ObjectType<Message>>();
            base.Configure(descriptor);
        }
        private readonly IUnitOfWork _uow;

        public MessageQuery(IUnitOfWork uow)
        {
            this._uow = uow;
        }

        public async Task<IQueryable<IMessage>> Messages()
        {
            return await _uow.ManageableMessages();
        }

        public async Task<IQueryable<Message>> UnreadMessages()
        {
            return await _uow.Request(new GetUnreadMessagesRequest());
        }

        public async Task<IQueryable<Message>> ReadMessages()
        {
            return await _uow.Request(new GetReadMessagesRequest());
        }
    }
}
