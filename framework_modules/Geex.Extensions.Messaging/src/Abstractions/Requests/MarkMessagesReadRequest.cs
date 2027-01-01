using System.Collections.Generic;
using MediatX;

namespace Geex.Extensions.Messaging.Requests
{
    public record MarkMessagesReadRequest : IRequest
    {
        /// <summary>V11 回执标读（优先）；与 MessageIds 同时传入时以 Receipts 为准。</summary>
        public List<MessageReceipt>? Receipts { get; set; }

        /// <summary>pims 旧契约：按消息正文 Id 标读当前用户的投递，Handler 内物化为当前回执后走 V11 流程。缺省为空集（防止旧中间件对 null 取 Distinct）。</summary>
        public List<string>? MessageIds { get; set; } = [];
        public string UserId { get; set; }
    }
}
