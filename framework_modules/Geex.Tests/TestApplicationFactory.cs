using Autofac.Extensions.DependencyInjection;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Volo.Abp.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex.Tests;

public class TestApplicationFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await IntegrationTestDataCleaner.CleanAsync();
    }

    /// <inheritdoc />
    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
    }

    /// <inheritdoc />
    protected override IHostBuilder? CreateHostBuilder()
    {
        return Program.CreateHostBuilder();
    }

    /// <inheritdoc />
    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = builder.Build();
        host.Start();
        return host;
    }
}
public class Program
{
    public static IHostBuilder CreateHostBuilder() => CreateModuleHost<TestModule>();

    public static IHostBuilder CreateModuleHost<TModule>() where TModule : IAbpModule
    {
        return Host.CreateDefaultBuilder()
            .UseServiceProviderFactory(new AutofacServiceProviderFactory())
            .ConfigureLogging((ctx, builder) =>
            {
                builder.AddGeexConsole();
            })
            .ConfigureWebHostDefaults(webBuilder =>
            {
                webBuilder.UseEnvironment("Test");
                webBuilder.ConfigureServices((_, services) =>
                {
                    services.AddApplication<TModule>();
                });
                // Configure takes an Action. Start on the thread pool so synchronous migration waits
                // cannot block a test synchronization context that their continuations need.
                webBuilder.Configure(app => Task.Run(() => app.InitializeApplicationAsync()).GetAwaiter().GetResult());
            });
    }
}
