using Geex.Extensions.Favorites.Gql;
using Geex.Extensions.Settings;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex.Extensions.Favorites;

[DependsOn(typeof(SettingsModule))]
public class FavoritesModule : GeexModule<FavoritesModule, FavoritesModuleOptions>
{
    protected override string ClientModuleName => ModuleDisplayName;

    protected override void ConfigureModuleServices(ServiceConfigurationContext context)
    {
        SchemaBuilder.TryAddTypeInterceptor<FavoriteTitleFieldInterceptor>();
    }
}

public class FavoritesModuleOptions : GeexModuleOptions { }
