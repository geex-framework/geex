using Geex.Extensions.Settings.Core.Handlers;
using Geex.Extensions.Settings.Gql;
using Microsoft.Extensions.DependencyInjection;

using Volo.Abp.Modularity;

namespace Geex.Extensions.Settings
{
    [DependsOn(
        typeof(GeexCoreModule)
    )]
    public class SettingsModule : GeexModule<SettingsModule, SettingsModuleOptions>
    {
        protected override void ConfigureModuleServices(ServiceConfigurationContext context)
        {
            context.Services.AddScoped<SettingHandler>();
            context.Services.AddScoped<ISettingService>(sp => sp.GetRequiredService<SettingHandler>());
            SchemaBuilder.AddErrorFilter<SettingKeyErrorFilter>();
        }
    }
}
