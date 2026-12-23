using MediatX;

namespace Geex.Extensions.Payments.Requests;

public record CreatePaymentRefundRequest : IRequest<IPaymentRefund>
{
    public string ClientSn { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string? RefundRequestNo { get; init; }

    // 仅业务编排服务可声明归属. 通用退款输入不接受业务单号.
    [HotChocolate.GraphQLIgnore, System.Text.Json.Serialization.JsonIgnore]
    public IPaymentRefundReservation? Reservation { get; init; }
}
