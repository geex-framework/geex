using Geex.Extensions.Settings.Core.Handlers;
using Microsoft.Extensions.DependencyInjection;

using Volo.Abp.Modularity;

namespace Geex.Extensions.Settings
{
    [DependsOn(
        typeof(GeexCoreModule)
    )]
    public class SettingsModule : GeexModule<SettingsModule, SettingsModuleOptions>
    {
        protected override string ClientModuleName => ModuleDisplayName;

        protected override void ConfigureModuleServices(ServiceConfigurationContext context)
        {
            context.Services.AddScoped<SettingHandler>();
            context.Services.AddScoped<ISettingService>(sp => sp.GetRequiredService<SettingHandler>());
        }
    }
}
