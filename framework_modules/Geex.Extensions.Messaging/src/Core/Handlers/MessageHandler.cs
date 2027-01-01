using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.ClientNotification;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Geex.MultiTenant;
using HotChocolate.Subscriptions;
using Microsoft.Extensions.DependencyInjection;

using MediatX;
using MongoDB.Driver;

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
        private readonly bool _legacyIdempotentRead;

        public MessageHandler(IUnitOfWork uow, ICurrentUser currentUser, LazyService<ITopicEventSender> sender,
            LegacyIdentityBehaviorOptions? legacy = null)
        {
            Uow = uow;
            this.CurrentUser = currentUser;
            Sender = sender;
            _legacyIdempotentRead = legacy?.Enabled == true;
        }

        public Task Handle(DeleteMessageDistributionsRequest request, CancellationToken cancellationToken)
            => Uow.WithdrawDeliveriesAsync(request, requireManagement: false, cancellationToken);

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
            // pims 兼容壳：旧调用只传 MessageIds 时，按当前收件人物化投递行并构造当前回执，
            // 之后统一走 V11 Receipts+Generation 防误标与 AfterSave 实时推送流程。
            if ((request.Receipts == null || request.Receipts.Count == 0) && request.MessageIds is { Count: > 0 })
            {
                var messageIds = request.MessageIds;
                request.Receipts = Uow.Query<MessageDistribution>()
                    .Where(x => x.ToUserId == request.UserId && messageIds.Contains(x.MessageId))
                    .ToList()
                    .Select(x => new MessageReceipt(x.Id, x.Generation ?? ""))
                    .ToList();
            }
            if (request.Receipts == null || request.Receipts.Count == 0) return Task.CompletedTask;
            var receipts = request.Receipts.ToHashSet();
            var ids = receipts.Select(x => x.Id).ToArray();
            var deliveries = Uow.Query<MessageDistribution>()
                .Where(x => x.ToUserId == request.UserId && ids.Contains(x.Id)).ToList();
            if (!receipts.SetEquals(deliveries.Select(x => new MessageReceipt(x.Id, x.Generation ?? ""))))
                throw new WriteConflictException(WriteConflictReason.SelectionChanged, "投递已变更, 请刷新收件箱.");
            if (deliveries.Count > 1 && !Uow.DbContext.SupportTransaction)
                throw new InvalidOperationException("Marking several deliveries read requires a transaction.");
            if (deliveries.All(row => row.IsRead)) return Task.CompletedTask;
            if (_legacyIdempotentRead && request.MessageIds is { Count: > 0 })
                return MarkLegacyMessagesReadAsync(request, deliveries, cancellationToken);
            foreach (var delivery in deliveries)
                delivery.IsRead = true;

            NotifyRead(request.UserId);
            return Task.CompletedTask;
        }

        private async Task MarkLegacyMessagesReadAsync(MarkMessagesReadRequest request, List<MessageDistribution> deliveries,
            CancellationToken cancellationToken)
        {
            var changed = false;
            var collection = Uow.DbContext.Collection<MessageDistribution>();
            foreach (var delivery in deliveries.Where(row => !row.IsRead))
            {
                var filter = Builders<MessageDistribution>.Filter.Where(row => row.Id == delivery.Id
                    && row.ToUserId == request.UserId && row.Generation == delivery.Generation);
                var result = await collection.UpdateOneAsync(Uow.DbContext.Session, filter,
                    Builders<MessageDistribution>.Update.Set(row => row.IsRead, true), cancellationToken: cancellationToken);
                if (result.MatchedCount == 0 && !await collection.Find(Uow.DbContext.Session,
                        filter & Builders<MessageDistribution>.Filter.Where(row => row.IsRead)).AnyAsync(cancellationToken))
                    throw new WriteConflictException(WriteConflictReason.SelectionChanged, "投递已变更, 请刷新收件箱.");
                changed |= result.ModifiedCount > 0;
            }
            if (changed) NotifyRead(request.UserId);
        }

        private void NotifyRead(string userId)
        {
            Uow.DbContext.AfterSave((typeof(MessageDistribution), userId), async () =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await Uow.ClientNotify(new DataChangeClientNotify(DataChangeType.FromValue(nameof(MessageDistribution))), timeout.Token, userId);
            });
        }

        public Task<MessageInbox> Handle(GetUnreadMessagesRequest request, CancellationToken cancellationToken)
            => Task.FromResult(ReceivedMessages(isRead: false));

        public Task<MessageInbox> Handle(GetReadMessagesRequest request, CancellationToken cancellationToken)
            => Task.FromResult(ReceivedMessages(isRead: true));

        private MessageInbox ReceivedMessages(bool isRead)
        {
            // 投递回执和用于移除的正文版本必须来自同一快照, 避免两次读取之间重发.
            Uow.DbContext.TryEnsureTransaction();
            var receipts = Uow.Query<MessageDistribution>()
                .Where(x => x.IsRead == isRead && x.ToUserId == CurrentUser.UserId)
                .Select(x => new { x.Id, x.MessageId, x.Generation })
                .ToDictionary(x => x.MessageId, x => new MessageReceipt(x.Id, x.Generation ?? ""));
            var ids = receipts.Keys.ToArray();
            var messages = Uow.Query<Message>().Where(x => ids.Contains(x.Id));
            // pims 公共消息放行：空租户标签的系统广播仍由精确收件人限定可见范围（实体已无全局租户过滤器）。
            var tenantCode = Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code;
            if (!string.IsNullOrEmpty(tenantCode))
            {
                messages = messages.Where(x => x.TenantCode == null || x.TenantCode == "" || x.TenantCode == tenantCode);
            }
            messages = messages.OrderByDescending(x => x.CreatedOn).ThenByDescending(x => x.Id);
            return new MessageInbox(messages, receipts);
        }

        public Task Handle(SendNotificationMessageRequest request, CancellationToken cancellationToken)
        {
            var message = Uow.Query<Message>().First(x => x.Id == request.MessageId);
            // pims 兼容壳：旧调用不传 Revision 时取当前正文版本（等同于不做快照断言），保存期仍有乐观锁兜底。
            message.RequireRevision(request.Revision ?? message.Revision ?? "");
            message.SendTo(request.ToUserIds.Distinct().ToArray());
            return Task.CompletedTask;
        }

        public async Task<IMessage> Handle(CreateMessageRequest request, CancellationToken cancellationToken)
        {
            var message = new Message(request.Text, request.Severity, request.Meta)
            {
                FromUserId = CurrentUser.UserId,
                // 租户打标：有租户上下文归属该租户；无上下文的宿主任务写空串表示公共消息（V11 启动自检禁止 null），
                // 可见性沿用 pims“公共放行 + 精确收件人限定”语义。
                TenantCode = Uow.ServiceProvider.GetService<ICurrentTenant>()?.Code ?? string.Empty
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
