using Geex.Extensions.Identity;
using Microsoft.Extensions.DependencyInjection;
using Geex.Extensions.Settings;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.Favorites;

using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex.Extensions.ApprovalFlows;

[DependsOn(
    typeof(GeexCoreModule),
    typeof(IdentityModule),
    typeof(SettingsModule),
    typeof(FavoritesModule),
    typeof(BlobStorageModule)
)]
public class ApprovalFlowModule : GeexModule<ApprovalFlowModule, ApprovalFlowModuleOptions>
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        context.Services.AddScoped<IUserHandoverCheck, ApprovalFlowHandoverCheck>();
        SchemaBuilder.AddInterfaceType<IApproveEntity>(x =>
                {
                    x.BindFieldsExplicitly();
                    //x.Implements<IEntityType>();
                    x.Field(y => y.ApproveStatus);
                    x.Field(y => y.Submittable);
                })
                .AddEnumType<ApproveStatus>();
        SchemaBuilder.TryAddTypeInterceptor<ApproveEntityTypeInterceptor>();
        base.ConfigureServices(context);
    }

    public override void OnPreApplicationInitialization(ApplicationInitializationContext context)
    {
        var app = context.GetApplicationBuilder();
        base.OnPreApplicationInitialization(context);
    }
}
