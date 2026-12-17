using MediatX;

namespace Geex.Extensions.Payments.Requests;

public record ConfirmPaymentReviewRequest(string ClientSn) : IRequest<IPayment>;
