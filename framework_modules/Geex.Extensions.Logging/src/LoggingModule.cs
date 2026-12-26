using System.Diagnostics;
using Elastic.Apm.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex.Extensions.Logging
{
    [DependsOn(typeof(GeexCoreModule))]
    public class LoggingModule : GeexModule<LoggingModule, LoggingModuleOptions>
    {
        protected override void ConfigureModuleServices(ServiceConfigurationContext context)
        {
            SchemaBuilder
                .AddGeexTracing();
        }

        /// <inheritdoc />
        public override void OnPreApplicationInitialization(ApplicationInitializationContext context)
        {
            if (!IsModuleEnabled) return;
            var app = context.GetApplicationBuilder();
            app.Use(async (http, next) =>
            {
                using var fallback = Activity.Current == null ? new Activity("Geex.HttpRequest").SetIdFormat(ActivityIdFormat.W3C).Start() : null;
                http.Response.Headers["X-Trace-Id"] = Activity.Current!.TraceId.ToString();
                await next(http);
            });
            if (this.ModuleOptions?.ElasticApm?.Enabled == true)
            {
                app.UseElasticApm(this.ModuleOptions.ConfigurationSection.GetSection(nameof(LoggingModuleOptions.ElasticApm)));
            }
            base.OnPreApplicationInitialization(context);
        }
    }
}
