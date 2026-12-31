using Microsoft.Extensions.DependencyInjection.Extensions;
using Volo.Abp.Modularity;

namespace Geex.Extensions.BackgroundJob
{
    [DependsOn(typeof(GeexCoreModule))]
    public class BackgroundJobModule : GeexModule<BackgroundJobModule, BackgroundJobModuleOptions>
    {
        protected override string ClientModuleName => ModuleDisplayName;

        protected override void ConfigureModuleServices(ServiceConfigurationContext context)
        {
            context.Services.TryAddSingleton<FireAndForgetTaskScheduler>(sp => new FireAndForgetTaskScheduler(sp));
        }
    }
}
