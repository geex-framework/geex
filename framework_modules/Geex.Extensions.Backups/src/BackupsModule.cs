using Geex.Extensions.BackgroundJob;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.Backups.Core.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex.Extensions.Backups;

[DependsOn(typeof(BackgroundJobModule), typeof(BlobStorageModule), typeof(Geex.Extensions.Messaging.MessagingModule))]
public class BackupsModule : GeexModule<BackupsModule, BackupsModuleOptions>
{
    protected override string ClientModuleName => ModuleDisplayName;

    protected override void ConfigureModuleServices(ServiceConfigurationContext context)
    {
        RegisterJobs(context.Services, ModuleOptions);
    }

    internal static void RegisterJobs(IServiceCollection services, BackupsModuleOptions options)
    {
        if (!options.Enabled) return;
        // Execution has a shutdown lifecycle even when no Cron job is registered.
        services.AddSingleton<BackupsExecution>();
        services.AddHostedService(sp => sp.GetRequiredService<BackupsExecution>());
        if (!options.IsAutomaticEnabled(services.GetSingletonInstance<BackgroundJobModuleOptions>()))
            return;
        options.ValidateAutomatic(services.GetSingletonInstance<GeexCoreModuleOptions>());
        services.AddJob<BackupsJob>();
    }
}
