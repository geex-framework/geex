using MediatX;

namespace Geex.Extensions.Payments.Events;

public record PaymentRefundFailedEvent(string ClientSn, string RefundRequestNo, decimal Amount) : IEvent;
