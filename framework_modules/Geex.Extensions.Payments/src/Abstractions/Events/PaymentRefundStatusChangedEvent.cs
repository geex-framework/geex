using MediatX;

namespace Geex.Extensions.Payments.Events;

public record PaymentRefundStatusChangedEvent(string ClientSn, string RefundRequestNo, decimal Amount,
    PaymentRefundStatusEnum Status, DateTimeOffset? FinishedAt) : IEvent;
