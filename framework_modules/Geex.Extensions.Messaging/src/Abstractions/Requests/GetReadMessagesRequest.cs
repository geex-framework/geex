using MediatX;

namespace Geex.Extensions.Messaging.Requests
{
    public record GetReadMessagesRequest : IRequest<MessageInbox>
    {
    }
}
