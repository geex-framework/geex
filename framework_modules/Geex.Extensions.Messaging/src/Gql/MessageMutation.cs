using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.Core;
using Geex.Extensions.Messaging.Requests;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.Messaging.Gql
{
    public sealed class MessageMutation : MutationExtension<MessageMutation>
    {
        private readonly IUnitOfWork _uow;

        public MessageMutation(IUnitOfWork uow)
        {
            this._uow = uow;
        }

        protected override void Configure(IObjectTypeDescriptor<MessageMutation> descriptor)
        {
            descriptor.Field(x => x.CreateMessage(default!)).Authorize();
            descriptor.Field(x => x.MarkMessagesRead(default!)).Authorize();
            descriptor.Field(x => x.DeleteMessageDistributions(default!)).Authorize();
            descriptor.Field(x => x.SendMessage(default!)).Authorize();
            descriptor.Field(x => x.EditMessage(default!)).Authorize();
            descriptor.Field(x => x.DeleteMessage(default!)).Authorize();
            base.Configure(descriptor);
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
                await _uow.RequireManagedMessage(request.MessageId);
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
            await _uow.RequireManagedMessage(request.MessageId);
            await _uow.Request(request);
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
