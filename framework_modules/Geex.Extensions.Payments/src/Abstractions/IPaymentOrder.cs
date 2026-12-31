using Geex.Extensions.Payments.Requests;
using MongoDB.Entities;

namespace Geex.Extensions.Payments;

/// <summary>由业务模块在支付登记工作单元中按当前租户批量查找其负责的订单.</summary>
public interface IPaymentOrderSource
{
    /// <summary>仅用于本来源的批量查询和结果匹配. 默认按原始订单号区分大小写.</summary>
    string NormalizeId(string id) => id;

    IReadOnlyList<IPaymentOrder> Find(IReadOnlyCollection<string> ids);
}

/// <summary>按业务订单校验登记意图. 同号回读不会再次登记.</summary>
public interface IPaymentOrder : IRevisioned
{
    void RegisterPayment(IPayment payment);
    /// <summary>在已登记的预下单恢复前核对原订单归属和当前可收款状态.</summary>
    void ValidatePaymentRecovery(IPayment payment);
    /// <summary>登记时核对原申请. 每次领取发送权时 recovering 为 true, 此时须核对原审批已提交且仍是本次申请.</summary>
    void ValidateRefund(IPayment payment, CreatePaymentRefundRequest request, bool recovering);
}
