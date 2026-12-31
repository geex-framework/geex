using Geex.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Volo.Abp;

namespace Geex.Tests;

[Collection(nameof(ExtensionTestsCollection))]
[Trait("Host", "Extensions")]
public abstract class ExtensionTestsBase(ExtensionTestApplicationFactory factory) : TestsBase(factory)
{
    protected IDisposable WithCompetingWrite(Func<GeexDbContext, Task> beforeSave) =>
        factory.WithCompetingWrite(beforeSave);
}

[CollectionDefinition(nameof(ExtensionTestsCollection), DisableParallelization = true)]
public sealed class ExtensionTestsCollection : ICollectionFixture<ExtensionTestApplicationFactory>;

public sealed class ExtensionTestApplicationFactory : WebApplicationFactory<Program>
{
    private Func<GeexDbContext, Task>? _beforeSave;

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureTestServices(services =>
        services.Replace(ServiceDescriptor.Scoped<IUnitOfWork>(sp =>
        {
            var work = new GeexDbContext(sp);
            if (_beforeSave is { } callback) work.PreSaveChanges += () => callback(work);
            return work;
        })));

    internal IDisposable WithCompetingWrite(Func<GeexDbContext, Task> beforeSave)
    {
        _beforeSave = beforeSave;
        return new DisposeAction(() => _beforeSave = null);
    }

    protected override IHostBuilder CreateHostBuilder()
    {
        var mongo = Environment.GetEnvironmentVariable("GEEX_APPROVAL_TEST_MONGO")
            ?? throw new InvalidOperationException("GEEX_APPROVAL_TEST_MONGO is required.");
        var url = MongoUrl.Create(mongo);
        if (url.Server.Host != "127.0.0.1" || !url.DatabaseName.StartsWith("geex_approval_", StringComparison.Ordinal))
            throw new InvalidOperationException("Extension tests require an isolated local database.");
        var redisPort = Environment.GetEnvironmentVariable("GEEX_APPROVAL_TEST_REDIS_PORT")
            ?? throw new InvalidOperationException("GEEX_APPROVAL_TEST_REDIS_PORT is required.");
        return Program.CreateHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["GeexCoreModuleOptions:ConnectionString"] = mongo,
                ["GeexCoreModuleOptions:AutoMigration"] = "true",
                ["GeexCoreModuleOptions:Redis:Hosts:0:Host"] = "127.0.0.1",
                ["GeexCoreModuleOptions:Redis:Hosts:0:Port"] = redisPort,
                ["GeexCoreModuleOptions:Redis:Password"] = "",
                ["GeexCoreModuleOptions:Redis:Database"] = Environment.GetEnvironmentVariable("GEEX_APPROVAL_TEST_REDIS_DATABASE") ?? "0",
                ["BackgroundJobModuleOptions:Disabled"] = "true",
                ["BackupsModuleOptions:Enabled"] = "true",
                ["BackupsModuleOptions:AutomaticEnabled"] = "false",
                ["MockingModuleOptions:Enabled"] = "true",
            }));
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = builder.Build();
        host.Start();
        return host;
    }
}
