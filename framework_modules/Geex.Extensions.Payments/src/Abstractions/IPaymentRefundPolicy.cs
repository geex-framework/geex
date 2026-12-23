using Geex.Extensions.Payments.Requests;

namespace Geex.Extensions.Payments;

/// <summary>业务模块审查其关联支付单的退款入口与金额. 仅供服务端调用.</summary>
public interface IPaymentRefundPolicy
{
    Task ValidateAsync(IPayment payment, CreatePaymentRefundRequest request, CancellationToken ct);
}

/// <summary>在支付申请/明确拒绝所在的本地事务中更新关联业务. 实现只能执行同一会话内的本地写入.</summary>
public interface IPaymentRefundReservation
{
    string BusinessOrderId { get; }
    Task ReserveAsync(CancellationToken ct);
    Task ReleaseAsync(CancellationToken ct);
}
