using HotChocolate;
using MediatX;

namespace Geex.Extensions.Messaging.Requests
{
    public record EditMessageRequest : IRequest
    {
        public Optional<string?> Text { get; set; }
        public Optional<MessageSeverityType?> Severity { get; set; }
        public required string Revision { get; init; }
        public string Id { get; set; }
        public Optional<MessageType?> MessageType { get; set; }
    }
}
