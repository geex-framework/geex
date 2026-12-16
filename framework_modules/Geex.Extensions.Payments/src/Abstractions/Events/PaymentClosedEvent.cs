using MediatX;

namespace Geex.Extensions.Payments.Events;

public record PaymentClosedEvent(string ClientSn, string? BusinessOrderId, PaymentStatusEnum Status) : IEvent;
