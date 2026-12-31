using System.Collections.Generic;
using MediatX;

namespace Geex.Extensions.Messaging.Requests
{
    public record SendNotificationMessageRequest : IRequest
    {
        public List<string> ToUserIds { get; set; }

        /// <summary>可选：调用方持有的正文版本快照。pims 旧调用不传时由 Handler 取当前正文版本。</summary>
        public string? Revision { get; set; }
        public string MessageId { get; set; }
    }
}
