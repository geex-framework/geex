using Geex.Extensions.Payments.Requests;
using MongoDB.Entities;

namespace Geex.Extensions.Payments;

/// <summary>由业务模块在支付登记工作单元中按当前租户批量查找其负责的订单.</summary>
public interface IPaymentOrderSource
{
    IReadOnlyList<IPaymentOrder> Find(IReadOnlyCollection<string> ids);
}

/// <summary>在独立登记事务中校验业务意图. 同号回读不会再次调用.</summary>
public interface IPaymentOrder : IRevisioned
{
    void RegisterPayment(IPayment payment);
    /// <summary>在已登记的预下单恢复前核对原订单归属和当前可收款状态.</summary>
    void ValidatePaymentRecovery(IPayment payment);
    /// <summary>恢复时还须核对原审批已通过且仍是本次申请.</summary>
    void ValidateRefund(IPayment payment, CreatePaymentRefundRequest request, bool recovering);
}
