using Geex.Extensions.BackgroundJob;
using Geex.Extensions.Payments.Requests;
using Geex.Extensions.Payments.Core.Handlers;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Payments.Core.Tasks;

public record VirtualPaymentCallbackParam(string ClientSn, string TransactionId, string? TenantCode = null);

public class VirtualPaymentCallbackTask : FireAndForgetTask<VirtualPaymentCallbackParam>
{
    public VirtualPaymentCallbackTask(VirtualPaymentCallbackParam param) : base(param)
    {
    }

    public override async Task Run(CancellationToken token)
    {
        using var scope = ServiceProvider.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Param.TenantCode);
        var receipt = new CompletePaymentRequest(Param.ClientSn, Param.TransactionId);
        await new PaymentAttempts(uow).ReceivePayment(receipt, PaymentProviderEnum.Virtual, token);
    }
}

public record VirtualRefundCallbackParam(string RefundRequestNo, string? RefundTradeNo, string? ClientSn = null, string? TenantCode = null);

public class VirtualRefundCallbackTask : FireAndForgetTask<VirtualRefundCallbackParam>
{
    public VirtualRefundCallbackTask(VirtualRefundCallbackParam param) : base(param)
    {
    }

    public override async Task Run(CancellationToken token)
    {
        using var scope = ServiceProvider.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Param.TenantCode);
        var receipt = new CompletePaymentRefundRequest(Param.RefundRequestNo, Param.RefundTradeNo, ClientSn: Param.ClientSn);
        await new PaymentAttempts(uow).ReceiveRefund(receipt, PaymentProviderEnum.Virtual, token);
    }
}
