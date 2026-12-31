using Geex.Extensions.Identity;
using Geex.Extensions.MultiTenant.Api;
using Geex.Extensions.MultiTenant.Core;
using Geex.Extensions.MultiTenant.Core.Providers;
using Geex.Extensions.MultiTenant.Gql;
using Geex.MultiTenant;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex.Extensions.MultiTenant
{
    [DependsOn(typeof(IdentityModule))]
    public class MultiTenantModule : GeexModule<MultiTenantModule>
    {
        protected override string ClientModuleName => ModuleDisplayName;

        /// <inheritdoc />
        public override void ConfigureServices(ServiceConfigurationContext context)
        {
            context.Services.AddMultiTenant();
            SchemaBuilder.AddErrorFilter<TenantCodeErrorFilter>();
            context.Services.TryAddTransient<IExternalTenantSyncProvider, NoOpExternalTenantSyncProvider>();
            base.ConfigureServices(context);
        }

        /// <inheritdoc />
        public override void OnApplicationInitialization(ApplicationInitializationContext context)
        {
            context.GetApplicationBuilder().Use((http, next) =>
            {
                // Socket identity is established by connection_init after the HTTP upgrade.
                if (!http.WebSockets.IsWebSocketRequest &&
                    http.RequestServices.GetService<ICurrentTenantResolver>() is CurrentTenantResolver resolver)
                    resolver.Bind(http);

                return next(http);
            });
            base.OnApplicationInitialization(context);
        }
    }
}
