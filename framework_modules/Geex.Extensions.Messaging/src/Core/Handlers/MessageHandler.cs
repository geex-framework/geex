using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Geex.MultiTenant;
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

        public async Task Handle(DeleteMessageDistributionsRequest request, CancellationToken cancellationToken)
        {
            await Uow.DeleteAsync<MessageDistribution>(x => request.UserIds.Contains(x.ToUserId) && request.MessageId == request.MessageId, cancellationToken);
        }

        public async Task<bool> Handle(DeleteMessageRequest request, CancellationToken cancellationToken)
        {
            _ = Uow.Query<Message>().FirstOrDefault(x => x.Id == request.MessageId
                    && (CurrentUser.IsSuperAdmin
                        || x.FromUserId == CurrentUser.UserId
                        || Uow.Query<MessageDistribution>().Any(d => d.MessageId == request.MessageId && d.ToUserId == CurrentUser.UserId)))
                ?? throw new BusinessException(GeexExceptionType.NotFound, message: "Message not found.");

            await Uow.DeleteAsync<MessageDistribution>(x => x.MessageId == request.MessageId, cancellationToken);
            await Uow.DeleteAsync<Message>(x => x.Id == request.MessageId, cancellationToken);
            return true;
        }

        public async Task Handle(MarkMessagesReadRequest request, CancellationToken cancellationToken)
        {
            await Uow.DbContext.Update<MessageDistribution>().Match(x => request.MessageIds.Contains(x.MessageId) && request.UserId == x.ToUserId).Modify(x => x.IsRead, true).ExecuteAsync(cancellationToken);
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
            await message.DistributeAsync(request.ToUserIds.ToArray());

            var published = false;
            Uow.PostSaveChanges += async () =>
            {
                if (published) return;
                try
                {
                    using var timeout = new CancellationTokenSource(System.TimeSpan.FromSeconds(5));
                    await Uow.ClientNotify(new NewMessageClientNotify(message), timeout.Token, request.ToUserIds.ToArray());
                    published = true;
                }
                catch (System.Exception exception)
                {
                    Uow.ServiceProvider.GetService<ILogger<MessageHandler>>()?.LogWarning(
                        exception, "Message {MessageId} saved but realtime delivery failed.", message.Id);
                }
            };
        }

        public async Task<IMessage> Handle(CreateMessageRequest request, CancellationToken cancellationToken)
        {
            var message = new Message(request.Text, request.Severity, request.Meta);
            // 租户打标(2026-12-31): 有租户上下文的消息归属该租户, 避免空租户标签在任意租户可见(收件分发+租户双保险);
            // 无租户上下文的宿主任务(备份/定时广播等)保持 null, 沿用"精确收件人限定"的广播语义
            var tenantCode = Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            if (!string.IsNullOrEmpty(tenantCode))
            {
                message.TenantCode = tenantCode;
            }
            Uow.Attach(message);
            return message;
        }

        public async Task Handle(EditMessageRequest request, CancellationToken cancellationToken)
        {
            var message = await Uow.Query<Message>().OneAsync(request.Id);
            if (!string.IsNullOrEmpty(request.Text))
            {
                message.Title = request.Text;
            }
            if (request.Severity.HasValue)
            {
                message.Severity = request.Severity.Value;
            }
            if (request.MessageType.HasValue)
            {
                message.MessageType = request.MessageType.Value;
            }
        }
    }
}
