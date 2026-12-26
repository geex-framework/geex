using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Payments.Extensions;

internal static class PaymentsEndpointExtensions
{
    public static void UsePaymentsNotify(this IEndpointRouteBuilder endpoints)
    {
        var options = endpoints.ServiceProvider.GetRequiredService<PaymentsModuleOptions>();

        endpoints.Map(options.ShouqianbaNotifyPath, async context =>
        {
            var provider = ResolveNotifyProvider(context.RequestServices, options);
            await WriteResultAsync(context, await provider.HandlePaymentNotifyAsync(context.Request, context.RequestAborted));
        }).AllowAnonymous();

        if (!options.UseVirtualTransaction) return;
        endpoints.Map(options.ShouqianbaRefundNotifyPath, async context =>
        {
            var provider = ResolveNotifyProvider(context.RequestServices, options);
            await WriteResultAsync(context, await provider.HandleRefundNotifyAsync(context.Request, context.RequestAborted));
        }).AllowAnonymous();
    }

    private static IPaymentProvider ResolveNotifyProvider(IServiceProvider services, PaymentsModuleOptions options)
    {
        var providers = services.GetServices<IPaymentProvider>().ToDictionary(x => x.Provider);
        if (options.UseVirtualTransaction && providers.TryGetValue(PaymentProviderEnum.Virtual, out var virtualProvider))
            return virtualProvider;
        return providers.GetValueOrDefault(PaymentProviderEnum.Shouqianba)
               ?? providers.Values.First();
    }

    private static async Task WriteResultAsync(HttpContext context, PaymentCallbackResult result)
    {
        var response = context.Response;
        response.ContentType = result.ContentType;
        response.StatusCode = result.Success ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;
        await response.WriteAsync(result.ResponseBody, context.RequestAborted);
    }
}
