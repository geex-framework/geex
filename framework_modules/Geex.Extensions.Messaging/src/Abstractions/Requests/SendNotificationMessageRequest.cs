using System.Collections.Generic;
using MediatX;

namespace Geex.Extensions.Messaging.Requests
{
    public record SendNotificationMessageRequest : IRequest
    {
        public List<string> ToUserIds { get; set; }
        public required string Revision { get; init; }
        public string MessageId { get; set; }
    }
}
