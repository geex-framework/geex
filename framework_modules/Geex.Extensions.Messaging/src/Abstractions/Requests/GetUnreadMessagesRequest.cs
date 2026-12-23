using MediatX;

namespace Geex.Extensions.Messaging.Requests
{
    public record GetUnreadMessagesRequest : IRequest<MessageInbox>
    {
    }
}
