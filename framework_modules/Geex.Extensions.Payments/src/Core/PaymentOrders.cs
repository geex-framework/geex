using Geex.Extensions.Payments.Requests;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Payments.Core;

internal static class PaymentOrders
{
    internal static Dictionary<string, IPaymentOrder> Find(IUnitOfWork work, IReadOnlyCollection<string> ids)
    {
        var orders = new Dictionary<string, IPaymentOrder>();
        foreach (var source in work.ServiceProvider.GetServices<IPaymentOrderSource>())
        {
            var requested = ids.Distinct().ToLookup(source.NormalizeId);
            foreach (var order in source.Find(requested.Select(group => group.Key).ToArray()))
            foreach (var key in requested[source.NormalizeId(order.Id)])
                if (!orders.TryAdd(key, order))
                    throw new BusinessException(GeexExceptionType.Conflict, message: "业务订单归属不明确, 请先核实关联.");
        }
        return orders;
    }

    private static IPaymentOrder? Resolve(IUnitOfWork work, string? id, bool submittedByOrder, string? newRequestNo = null)
    {
        var order = string.IsNullOrWhiteSpace(id) ? null : Find(work, [id]).GetValueOrDefault(id);
        if (order is not null && !submittedByOrder)
        {
            var rejection = new BusinessException(GeexExceptionType.ValidationFailed, message: "该交易由业务订单管理, 请通过原订单办理.");
            throw newRequestNo is null ? rejection : new RequestNotRegisteredException(newRequestNo, rejection);
        }
        if (order is null && submittedByOrder)
        {
            var rejection = new WriteConflictException(WriteConflictReason.SelectionChanged, "关联的业务订单不存在, 请刷新后核实.");
            throw newRequestNo is null ? rejection : new RequestNotRegisteredException(newRequestNo, rejection);
        }
        return order;
    }

    internal static void RequireStandalone(IUnitOfWork work, IPayment payment)
        => Resolve(work, payment.BusinessOrderId, false);

    internal static void Register(IUnitOfWork work, IPayment payment, CreatePaymentRequest request)
    {
        var order = Resolve(work, payment.BusinessOrderId, request.BusinessOrderRevision != null, request.RequestNo);
        if (order is null) return;
        if (!work.DbContext.SupportTransaction)
            throw new BusinessException(GeexExceptionType.OnPurpose, message: "业务订单收款需要数据库事务支持.");
        // Only a new attempt reaches this check. A later commit or channel conflict cannot prove non-registration.
        try { order.RequireRevision(request.BusinessOrderRevision); }
        catch (WriteConflictException stale) { throw new RequestNotRegisteredException(request.RequestNo, stale); }
        order.RegisterPayment(payment);
    }

    internal static void ValidatePaymentRecovery(IUnitOfWork work, IPayment payment, bool managedByOrder)
        => Resolve(work, payment.BusinessOrderId, managedByOrder)?.ValidatePaymentRecovery(payment);

    internal static void ValidateRefund(IUnitOfWork work, IPayment payment, CreatePaymentRefundRequest request, bool recovering = false)
        => Resolve(work, payment.BusinessOrderId, request.BusinessRequestId != null, recovering ? null : request.RefundRequestNo)?.ValidateRefund(payment, request, recovering);
}
