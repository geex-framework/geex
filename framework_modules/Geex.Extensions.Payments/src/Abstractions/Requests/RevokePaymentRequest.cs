using MediatX;

namespace Geex.Extensions.Payments.Requests;

public record RevokePaymentRequest(string ClientSn, string Revision) : IRequest<IPayment>;
