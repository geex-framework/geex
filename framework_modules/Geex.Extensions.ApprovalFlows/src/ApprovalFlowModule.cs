using Geex.Extensions.Identity;
using Microsoft.Extensions.DependencyInjection;
using Geex.Extensions.Settings;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.Favorites;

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
    protected override string ClientModuleName => "approvalFlows";

    protected override void ConfigureModuleServices(ServiceConfigurationContext context)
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
    }
}
