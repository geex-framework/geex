using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Geex.Gql.Types;
using Geex.Extensions.Messaging.Core;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using HotChocolate.Types.Pagination;

namespace Geex.Extensions.Messaging.Gql
{
    public sealed class MessageQuery : QueryExtension<MessageQuery>
    {
        protected override void Configure(IObjectTypeDescriptor<MessageQuery> descriptor)
        {
            descriptor.Field(x => x.Messages(default))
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
                x.Field(y => y.Time);
            });
            descriptor.Field(x => x.UnreadMessages(default!))
                .UseOffsetPaging<ObjectType<ReceivedMessage>>();
            descriptor.Field(x => x.ReadMessages(default!))
                .UseOffsetPaging<ObjectType<ReceivedMessage>>();
            base.Configure(descriptor);
        }
        private readonly IUnitOfWork _uow;

        public MessageQuery(IUnitOfWork uow)
        {
            this._uow = uow;
        }

        public async Task<IQueryable<IMessage>> Messages(string? toUserId = null)
        {
            var messages = await _uow.ManageableMessages();
            if (string.IsNullOrWhiteSpace(toUserId)) return messages;
            var ids = _uow.Query<MessageDistribution>().Where(receipt => receipt.ToUserId == toUserId)
                .Select(receipt => receipt.MessageId).ToArray();
            return messages.Where(message => ids.Contains(message.Id));
        }

        public async Task<CollectionSegment<ReceivedMessage>> UnreadMessages(IResolverContext context)
            => await Page(await _uow.Request(new GetUnreadMessagesRequest()), context);

        public async Task<CollectionSegment<ReceivedMessage>> ReadMessages(IResolverContext context)
            => await Page(await _uow.Request(new GetReadMessagesRequest()), context);

        private static async Task<CollectionSegment<ReceivedMessage>> Page(MessageInbox inbox, IResolverContext context)
        {
            var page = await inbox.Messages.ApplyOffsetPaginationAsync(context, cancellationToken: context.RequestAborted);
            var items = page.Items.Select(message => new ReceivedMessage(message.Id, message.Title, message.MessageType,
                message.Severity, message.CreatedOn, message.Meta, message.Content, message.FromUserId,
                inbox.Receipts[message.Id], message.Revision ?? "")).ToList();
            return new CollectionSegment<ReceivedMessage>(items, page.Info, page.GetTotalCountAsync);
        }
    }
}
