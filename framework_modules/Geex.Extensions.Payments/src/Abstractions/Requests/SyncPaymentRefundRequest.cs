using MediatX;

namespace Geex.Extensions.Payments.Requests;

public record SyncPaymentRefundRequest(string RefundRequestNo) : IRequest<IPaymentRefund>
{
    /// <summary>业务跟进作业提供原预留的释放操作. 普通查单无权重投.</summary>
    [HotChocolate.GraphQLIgnore, System.Text.Json.Serialization.JsonIgnore]
    public IPaymentRefundReservation? ResumeReservation { get; init; }
}
