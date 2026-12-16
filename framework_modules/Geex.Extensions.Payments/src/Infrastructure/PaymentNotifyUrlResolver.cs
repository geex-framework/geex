using Geex.MultiTenant;
using Microsoft.AspNetCore.WebUtilities;

namespace Geex.Extensions.Payments.Infrastructure;

public class PaymentNotifyUrlResolver(GeexCoreModuleOptions coreOptions, PaymentsModuleOptions paymentsOptions, ICurrentTenant tenant)
{
    public string GetPaymentNotifyUrl() => Resolve(paymentsOptions.ShouqianbaNotifyPath);

    public string GetRefundNotifyUrl() => Resolve(paymentsOptions.ShouqianbaRefundNotifyPath);

    private string Resolve(string path)
    {
        var url = $"{coreOptions.Host.TrimEnd('/')}{path}";
        var code = tenant.Code;
        return string.IsNullOrEmpty(code) ? url : QueryHelpers.AddQueryString(url, "__tenant", code);
    }
}
