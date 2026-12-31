using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.Core;
using Geex.Extensions.Messaging.Requests;
using Geex.Gql.Types;
using Geex.MultiTenant;

namespace Geex.Extensions.Messaging.Gql
{
    public sealed class MessageMutation : MutationExtension<MessageMutation>
    {
        private readonly IUnitOfWork _uow;

        public MessageMutation(IUnitOfWork uow)
        {
            this._uow = uow;
        }

        /// <summary>
        /// 标记消息已读
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        public async Task<bool> MarkMessagesRead(
            MarkMessagesReadRequest request)
        {
            if (request.UserId != _uow.GetCurrentUser()?.UserId)
                throw new BusinessException(GeexExceptionType.Forbidden, message: "只能标记本人收到的消息.");
            await _uow.Request(request);
            return true;
        }
        /// <summary>
        /// 删除消息分配
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        public async Task<bool> DeleteMessageDistributions(
            DeleteMessageDistributionsRequest request)
        {
            if (request.UserIds.Count != 1 || request.UserIds[0] != _uow.GetCurrentUser()?.UserId)
                await _uow.WithdrawDeliveriesAsync(request, requireManagement: true);
            else
                await _uow.Request(request);
            return true;
        }
        /// <summary>
        /// 发送消息
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        public async Task<bool> SendMessage(
            SendNotificationMessageRequest request)
        {
            var message = await _uow.RequireManagedMessage(request.MessageId);
            message.RequireRevision(request.Revision);
            var recipients = request.ToUserIds.Distinct().ToArray();
            if (recipients.Length > 0)
            {
                var existing = _uow.Query<IAuthUser>().InTenant(message.TenantCode)
                    .Where(user => recipients.Contains(user.Id)).Select(user => user.Id).ToHashSet();
                if (!existing.SetEquals(recipients))
                    throw new WriteConflictException(WriteConflictReason.SelectionChanged,
                        "收件人已变化, 本次未发送. 请刷新后重新选择收件人.", "toUserIds");
            }
            message.SendTo(recipients);
            return true;
        }

        /// <summary>
        /// 创建消息
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        public async Task<IMessage> CreateMessage(CreateMessageRequest request) => await _uow.Request(request);

        /// <summary>
        /// 编辑消息
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        public async Task<bool> EditMessage(
            EditMessageRequest request)
        {
            await _uow.Request(request);
            return true;
        }

        public async Task<bool> DeleteMessage(DeleteMessageRequest request)
        {
            return await _uow.Request(request);
        }

    }
}
