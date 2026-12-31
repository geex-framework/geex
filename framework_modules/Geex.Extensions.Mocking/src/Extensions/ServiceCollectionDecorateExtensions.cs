namespace Microsoft.Extensions.DependencyInjection;

public static class ServiceCollectionDecorateExtensions
{
    public static bool DecorateRegistered<TService>(
        this IServiceCollection services,
        Func<IServiceProvider, TService, TService> decorator)
        where TService : class
    {
        var decorated = false;
        for (var i = 0; i < services.Count; i++)
        {
            var original = services[i];
            if (original.IsKeyedService || original.ServiceType != typeof(TService)) continue;

            // 由容器管理原服务的生命周期. 装饰器依赖当前工作单元, 不能跨请求共享.
            var key = new object();
            var service = original.ServiceType;
            services.Add(original.ImplementationInstance is { } instance
                ? ServiceDescriptor.KeyedSingleton(service, key, instance)
                : original.ImplementationFactory is { } factory
                    ? ServiceDescriptor.DescribeKeyed(service, key, (sp, _) => factory(sp), original.Lifetime)
                    : ServiceDescriptor.DescribeKeyed(service, key, original.ImplementationType!, original.Lifetime));
            services[i] = ServiceDescriptor.Describe(service,
                sp => decorator(sp, sp.GetRequiredKeyedService<TService>(key)),
                original.Lifetime == ServiceLifetime.Singleton ? ServiceLifetime.Scoped : original.Lifetime);
            decorated = true;
        }
        return decorated;
    }
}
