using System;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Geex.MultiTenant;
using Geex.Notifications;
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
            => DeleteDistributions(x => x.MessageId == request.MessageId && request.UserIds.Contains(x.ToUserId), cancellationToken);

        private async Task DeleteDistributions(Expression<Func<MessageDistribution, bool>> match, CancellationToken token)
        {
            // 批量删除只命中已写入的投递. 同一工作单元尚未保存的投递也须撤回.
            var pending = Uow.DbContext.DomainEvents.OfType<EntityCreatedEvent<MessageDistribution>>()
                .Select(created => created.entity).ToArray();
            if (pending.Length > 0)
            {
                foreach (var row in pending.Where(match.Compile(preferInterpretation: true)))
                    await Uow.DbContext.RemoveOnSave(row, token);
            }
            // 立即批量删除须加入正文所在的事务. 无事务时沿用工作单元的延迟删除.
            if (!Uow.DbContext.SupportTransaction)
            {
                foreach (var row in Uow.Query<MessageDistribution>().Where(match).ToList())
                    await Uow.DbContext.RemoveOnSave(row, token);
                return;
            }

            var session = Uow.DbContext.Session;
            if (!session.IsInTransaction) session.StartTransaction();
            await Uow.DeleteAsync(match, token);
        }

        public async Task<bool> Handle(DeleteMessageRequest request, CancellationToken cancellationToken)
        {
            var message = Uow.Query<Message>().FirstOrDefault(x => x.Id == request.MessageId
                    && (CurrentUser.IsSuperAdmin
                        || x.FromUserId == CurrentUser.UserId
                        || Uow.Query<MessageDistribution>().Any(d => d.MessageId == request.MessageId && d.ToUserId == CurrentUser.UserId)))
                ?? throw new BusinessException(GeexExceptionType.NotFound, message: "Message not found.");

            await DeleteDistributions(x => x.MessageId == request.MessageId, cancellationToken);
            await Uow.DbContext.RemoveOnSave(message, cancellationToken);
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
            var messages = Uow.Query<Message>().Where(x => messageIds.Contains(x.Id));
            var tenantCode = Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            if (!string.IsNullOrEmpty(tenantCode))
            {
                // 原生消息允许空租户标签, 此时仍由精确收件人限定可见范围.
                messages = messages.Where(x => x.TenantCode == null || x.TenantCode == "" || x.TenantCode == tenantCode);
            }
            return messages.OrderByDescending(x => x.CreatedOn).ThenByDescending(x => x.Id);
        }

        public async Task Handle(SendNotificationMessageRequest request, CancellationToken cancellationToken)
        {
            var message = Uow.Query<Message>().First(x => x.Id == request.MessageId);
            var recipients = request.ToUserIds.Distinct().ToArray();
            // ClientNotify 将空名单视为广播, 定向消息只通知实际收件人.
            if (recipients.Length == 0) return;
            await message.DistributeAsync(recipients);

            Uow.DbContext.AfterSave(new object(), async () =>
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var filter = Builders<MessageDistribution>.Filter;
                    var committed = await Uow.DbContext.Collection<MessageDistribution>()
                        .Find(filter.Eq(row => row.MessageId, message.Id) & filter.In(row => row.ToUserId, recipients))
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
            var message = await Uow.Query<Message>().OneAsync(request.Id);
            if (request.Text.HasValue && string.IsNullOrWhiteSpace(request.Text.Value) ||
                request.Severity is { HasValue: true, Value: null } ||
                request.MessageType is { HasValue: true, Value: null })
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "消息标题/级别/类型不能为空.");
            if (request.Text.HasValue) message.Title = request.Text.Value!;
            if (request.Severity is { HasValue: true, Value: MessageSeverityType severity }) message.Severity = severity;
            if (request.MessageType is { HasValue: true, Value: MessageType type }) message.MessageType = type;
        }
    }
}
