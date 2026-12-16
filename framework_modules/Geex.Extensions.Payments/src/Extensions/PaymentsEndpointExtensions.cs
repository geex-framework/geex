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
            await HandleNotifyAsync(context, ct => provider.HandlePaymentNotifyAsync(context.Request, ct));
        });

        endpoints.Map(options.ShouqianbaRefundNotifyPath, async context =>
        {
            var provider = ResolveNotifyProvider(context.RequestServices, options);
            await HandleNotifyAsync(context, ct => provider.HandleRefundNotifyAsync(context.Request, ct));
        });
    }

    private static IPaymentProvider ResolveNotifyProvider(IServiceProvider services, PaymentsModuleOptions options)
    {
        var providers = services.GetServices<IPaymentProvider>().ToDictionary(x => x.Provider);
        if (options.UseVirtualTransaction && providers.TryGetValue(PaymentProviderEnum.Virtual, out var virtualProvider))
            return virtualProvider;
        return providers.GetValueOrDefault(PaymentProviderEnum.Shouqianba)
               ?? providers.Values.First();
    }

    private static async Task HandleNotifyAsync(HttpContext context, Func<CancellationToken, Task<PaymentCallbackResult>> handler)
    {
        var result = await handler(context.RequestAborted);
        var response = context.Response;
        response.ContentType = result.ContentType;
        response.StatusCode = result.Success ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;
        await response.WriteAsync(result.ResponseBody, context.RequestAborted);
    }
}
