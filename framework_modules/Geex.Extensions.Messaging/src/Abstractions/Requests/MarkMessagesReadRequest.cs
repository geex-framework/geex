using System.Collections.Generic;
using MediatX;

namespace Geex.Extensions.Messaging.Requests
{
    public record MarkMessagesReadRequest : IRequest
    {
        public required List<MessageReceipt> Receipts { get; init; }
        public string UserId { get; set; }
    }
}
