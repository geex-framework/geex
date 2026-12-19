using MediatX;

namespace Geex.Extensions.Payments.Requests;

public record SyncPaymentRefundRequest(string RefundRequestNo, string? ExpectedId = null) : IRequest<IPaymentRefund>;
