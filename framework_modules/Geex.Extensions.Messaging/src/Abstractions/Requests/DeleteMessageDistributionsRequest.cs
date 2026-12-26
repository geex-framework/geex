using System.Collections.Generic;
using MediatX;

namespace Geex.Extensions.Messaging.Requests
{
    public record DeleteMessageDistributionsRequest : IRequest
    {
        public required string Revision { get; set; }
        public string MessageId { get; set; }
        public List<string> UserIds { get; set; }
    }
}
