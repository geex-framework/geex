using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Geex.Extensions.Payments.Extensions;

internal static class PaymentsEndpointExtensions
{
    public static void UsePaymentsNotify(this IEndpointRouteBuilder endpoints)
    {
        var options = endpoints.ServiceProvider.GetRequiredService<PaymentsModuleOptions>();

        endpoints.Map(options.ShouqianbaNotifyPath, async context =>
        {
            var provider = ResolveNotifyProvider(context.RequestServices.GetServices<IPaymentProvider>().ToList(), options);
            await HandleNotifyAsync(context, ct => provider.HandlePaymentNotifyAsync(context.Request, ct));
        });

        endpoints.Map(options.ShouqianbaRefundNotifyPath, async context =>
        {
            var provider = ResolveNotifyProvider(context.RequestServices.GetServices<IPaymentProvider>().ToList(), options);
            await HandleNotifyAsync(context, ct => provider.HandleRefundNotifyAsync(context.Request, ct));
        });

        MapProviderNotify(endpoints, PaymentProviderEnum.Wechat, options.WechatNotifyPath, static (provider, request, ct) => provider.HandlePaymentNotifyAsync(request, ct));
        MapProviderNotify(endpoints, PaymentProviderEnum.Wechat, options.WechatRefundNotifyPath, static (provider, request, ct) => provider.HandleRefundNotifyAsync(request, ct));
    }

    private static void MapProviderNotify(
        IEndpointRouteBuilder endpoints,
        PaymentProviderEnum providerName,
        string path,
        Func<IPaymentProvider, HttpRequest, CancellationToken, Task<PaymentCallbackResult>> handle)
    {
        endpoints.Map(path, async context =>
        {
            var provider = context.RequestServices.GetServices<IPaymentProvider>().FirstOrDefault(x => x.Provider == providerName);
            if (provider is null)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync($"{{\"code\":\"FAIL\",\"message\":\"{providerName.Name} provider is not registered\"}}");
                return;
            }
            await HandleNotifyAsync(context, ct => handle(provider, context.Request, ct));
        });
    }

    private static IPaymentProvider ResolveNotifyProvider(IReadOnlyCollection<IPaymentProvider> providers, PaymentsModuleOptions options)
    {
        if (options.UseVirtualTransaction)
        {
            var virtualProvider = providers.FirstOrDefault(x => x.Provider == PaymentProviderEnum.Virtual);
            if (virtualProvider is not null) return virtualProvider;
        }
        return providers.FirstOrDefault(x => x.Provider == PaymentProviderEnum.Shouqianba) ?? providers.First();
    }

    private static async Task HandleNotifyAsync(HttpContext context, Func<CancellationToken, Task<PaymentCallbackResult>> handler)
    {
        var response = context.Response;
        try
        {
            var result = await handler(context.RequestAborted);
            response.ContentType = result.ContentType;
            response.StatusCode = result.Success ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;
            await response.WriteAsync(result.ResponseBody);
        }
        catch (Exception ex)
        {
            context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Geex.Extensions.Payments.Notify")
                .LogError(ex, "Payment notify handling failed");
            if (!response.HasStarted)
            {
                response.StatusCode = StatusCodes.Status500InternalServerError;
                response.ContentType = "application/json";
                await response.WriteAsync("{\"code\":\"FAIL\",\"message\":\"notify handling failed\"}");
            }
        }
        finally
        {
            if (!response.HasStarted)
                await response.StartAsync();
            await response.CompleteAsync();
        }
    }
}
