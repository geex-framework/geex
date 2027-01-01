using MediatX;

namespace Geex.Extensions.Messaging.Requests
{
    public record DeleteMessageRequest(string MessageId, string Revision) : IRequest<bool>;
}
