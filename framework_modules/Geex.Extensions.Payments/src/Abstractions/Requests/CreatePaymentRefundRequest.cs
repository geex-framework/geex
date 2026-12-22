using MediatX;

namespace Geex.Extensions.Payments.Requests;

public record CreatePaymentRefundRequest : IRequest<IPaymentRefund>
{
    public string ClientSn { get; init; } = string.Empty;
    public required string Revision { get; init; }
    public decimal Amount { get; init; }
    public required string RefundRequestNo { get; init; }
    [HotChocolate.GraphQLIgnore]
    public string? BusinessRequestId { get; init; }
}
