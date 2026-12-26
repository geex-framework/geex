using MediatX;

namespace Geex.Extensions.Payments.Events;

public record PaymentReviewRequiredEvent(string ClientSn, string? BusinessOrderId) : IEvent;
