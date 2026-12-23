using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.ClientNotification;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Geex.MultiTenant;
using MongoDB.Driver;
using MongoDB.Entities;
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
        IRequestHandler<GetUnreadMessagesRequest, MessageInbox>,
        IRequestHandler<GetReadMessagesRequest, MessageInbox>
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

        public async Task Handle(DeleteMessageDistributionsRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var context = Uow.DbContext;
            if (!context.SupportTransaction)
                throw new InvalidOperationException("Withdrawing deliveries requires a transaction.");
            if (!context.Session.IsInTransaction) context.Session.StartTransaction();
            var message = Uow.Query<Message>().SingleOrDefault(x => x.Id == request.MessageId);
            if (message == null || (message.Revision ?? "") != request.Revision)
                throw new WriteConflictException(WriteConflictReason.SelectionChanged, "投递已变更, 请刷新后重新选择收件人.");
            // 首投/重发和撤回都必须写入同一条消息, 包括在请求校验之后发生的竞争.
            if (await Uow.DeleteAsync<MessageDistribution>(
                x => x.MessageId == request.MessageId && request.UserIds.Contains(x.ToUserId), cancellationToken) > 0)
                message.MarkRevisionChanged();
        }

        public async Task<bool> Handle(DeleteMessageRequest request, CancellationToken cancellationToken)
        {
            var message = await Uow.RequireManagedMessage(request.MessageId);
            message.RequireRevision(request.Revision);

            await message.DeleteAsync(cancellationToken);
            return true;
        }

        public Task Handle(MarkMessagesReadRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var receipts = request.Receipts.ToHashSet();
            var ids = receipts.Select(x => x.Id).ToArray();
            var deliveries = Uow.Query<MessageDistribution>()
                .Where(x => x.ToUserId == request.UserId && ids.Contains(x.Id)).ToList();
            if (!receipts.SetEquals(deliveries.Select(x => new MessageReceipt(x.Id, x.Generation ?? ""))))
                throw new WriteConflictException(WriteConflictReason.SelectionChanged, "投递已变更, 请刷新收件箱.");
            if (deliveries.Count > 1 && !Uow.DbContext.SupportTransaction)
                throw new InvalidOperationException("Marking several deliveries read requires a transaction.");
            if (deliveries.All(row => row.IsRead)) return Task.CompletedTask;
            foreach (var delivery in deliveries)
                delivery.IsRead = true;

            // 同一收件人只需在提交后重查一次. 私有投递的变化不推进正文版本.
            var userId = request.UserId;
            Uow.DbContext.AfterSave((typeof(MessageDistribution), userId), async () =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await Uow.ClientNotify(new DataChangeClientNotify(DataChangeType.FromValue(nameof(MessageDistribution))), timeout.Token, userId);
            });
            return Task.CompletedTask;
        }

        public Task<MessageInbox> Handle(GetUnreadMessagesRequest request, CancellationToken cancellationToken)
            => Task.FromResult(ReceivedMessages(isRead: false));

        public Task<MessageInbox> Handle(GetReadMessagesRequest request, CancellationToken cancellationToken)
            => Task.FromResult(ReceivedMessages(isRead: true));

        private MessageInbox ReceivedMessages(bool isRead)
        {
            // 投递回执和用于移除的正文版本必须来自同一快照, 避免两次读取之间重发.
            var context = Uow.DbContext;
            if (context.SupportTransaction && !context.Session.IsInTransaction) context.Session.StartTransaction();
            var receipts = Uow.Query<MessageDistribution>()
                .Where(x => x.IsRead == isRead && x.ToUserId == CurrentUser.UserId)
                .Select(x => new { x.Id, x.MessageId, x.Generation })
                .ToDictionary(x => x.MessageId, x => new MessageReceipt(x.Id, x.Generation ?? ""));
            var ids = receipts.Keys.ToArray();
            var messages = Uow.Query<Message>().Where(x => ids.Contains(x.Id))
                .OrderByDescending(x => x.CreatedOn).ThenByDescending(x => x.Id);
            return new MessageInbox(messages, receipts);
        }

        public Task Handle(SendNotificationMessageRequest request, CancellationToken cancellationToken)
        {
            var message = Uow.Query<Message>().First(x => x.Id == request.MessageId);
            message.RequireRevision(request.Revision);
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
