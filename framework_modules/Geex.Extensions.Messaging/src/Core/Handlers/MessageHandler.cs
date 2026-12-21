using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Geex.MultiTenant;
using MongoDB.Driver;
using HotChocolate.Subscriptions;

using MediatX;

namespace Geex.Extensions.Messaging.Core.Handlers
{
    public class MessageHandler :
        ICommonHandler<IMessage, Message>,
        IRequestHandler<DeleteMessageDistributionsRequest>,
        IRequestHandler<DeleteMessageRequest, bool>,
        IRequestHandler<MarkMessagesReadRequest>,
        IRequestHandler<SendNotificationMessageRequest>,
        IRequestHandler<CreateMessageRequest, IMessage>,
        IRequestHandler<EditMessageRequest>,
        IRequestHandler<GetUnreadMessagesRequest, IQueryable<Message>>,
        IRequestHandler<GetReadMessagesRequest, IQueryable<Message>>
    {
        public IUnitOfWork Uow { get; }
        public ICurrentUser CurrentUser { get; }
        public LazyService<ITopicEventSender> Sender { get; }

        public MessageHandler(IUnitOfWork uow, ICurrentUser currentUser, LazyService<ITopicEventSender> sender)
        {
            Uow = uow;
            this.CurrentUser = currentUser;
            Sender = sender;
        }

        public Task Handle(DeleteMessageDistributionsRequest request, CancellationToken cancellationToken)
            => Uow.DeleteAsync<MessageDistribution>(
                x => x.MessageId == request.MessageId && request.UserIds.Contains(x.ToUserId), cancellationToken);

        public async Task<bool> Handle(DeleteMessageRequest request, CancellationToken cancellationToken)
        {
            var message = await Uow.RequireManagedMessage(request.MessageId);

            await message.DeleteAsync(cancellationToken);
            return true;
        }

        public Task Handle(MarkMessagesReadRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 标记已读和再次投递必须修改同一工作单元中的同一条记录.
            var deliveries = Uow.Query<MessageDistribution>()
                .Where(x => x.ToUserId == request.UserId && request.MessageIds.Contains(x.MessageId));
            foreach (var delivery in deliveries)
                delivery.IsRead = true;
            return Task.CompletedTask;
        }

        public Task<IQueryable<Message>> Handle(GetUnreadMessagesRequest request, CancellationToken cancellationToken)
            => Task.FromResult(ReceivedMessages(isRead: false));

        public Task<IQueryable<Message>> Handle(GetReadMessagesRequest request, CancellationToken cancellationToken)
            => Task.FromResult(ReceivedMessages(isRead: true));

        private IQueryable<Message> ReceivedMessages(bool isRead)
        {
            var messageIds = Uow.Query<MessageDistribution>()
                .Where(x => x.IsRead == isRead && x.ToUserId == CurrentUser.UserId)
                .Select(x => x.MessageId)
                .ToList();
            return Uow.Query<Message>().Where(x => messageIds.Contains(x.Id))
                .OrderByDescending(x => x.CreatedOn).ThenByDescending(x => x.Id);
        }

        public Task Handle(SendNotificationMessageRequest request, CancellationToken cancellationToken)
        {
            var message = Uow.Query<Message>().First(x => x.Id == request.MessageId);
            var recipients = request.ToUserIds.Distinct().ToArray();
            // ClientNotify 将空名单视为广播, 定向消息只通知实际收件人.
            if (recipients.Length == 0) return Task.CompletedTask;
            var deliveryIds = message.Distribute(recipients);

            Uow.DbContext.AfterSave(new object(), async () =>
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var filter = Builders<MessageDistribution>.Filter;
                    var committed = await Uow.DbContext.Collection<MessageDistribution>()
                        .Find(filter.Where(TenantScope.For<MessageDistribution>(message.TenantCode))
                            & filter.Eq(row => row.MessageId, message.Id)
                            & filter.In(row => row.Id, deliveryIds))
                        .Project(row => row.ToUserId).ToListAsync(timeout.Token);
                    if (committed.Count > 0)
                        await Uow.ClientNotify(new NewMessageClientNotify(message), timeout.Token, committed.Distinct().ToArray());
                }
                catch (Exception exception)
                {
                    Uow.ServiceProvider.GetService<ILogger<MessageHandler>>()?.LogWarning(
                        exception, "Message {MessageId} saved but realtime delivery failed.", message.Id);
                }
            });
            return Task.CompletedTask;
        }

        public async Task<IMessage> Handle(CreateMessageRequest request, CancellationToken cancellationToken)
        {
            var message = new Message(request.Text, request.Severity, request.Meta)
            {
                FromUserId = CurrentUser.UserId
            };
            Uow.Attach(message);
            return message;
        }

        public async Task Handle(EditMessageRequest request, CancellationToken cancellationToken)
        {
            var message = await Uow.RequireManagedMessage(request.Id);
            message.Edit(request);
        }
    }
}
