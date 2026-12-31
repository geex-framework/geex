using System.IO;
using Geex.Extensions.BlobStorage.Core;
using Geex.Extensions.BlobStorage.Extensions;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex.Extensions.BlobStorage
{
    [DependsOn(typeof(GeexCoreModule))]
    public class BlobStorageModule : GeexModule<BlobStorageModule, BlobStorageModuleOptions>
    {
        protected override string ClientModuleName => ModuleDisplayName;

        protected override void ConfigureModuleServices(ServiceConfigurationContext context)
        {
            SchemaBuilder.AddType<UploadType>();
            context.Services.AddMemoryCache();
            context.Services.AddDataProtection();
            context.Services.AddHostedService<UploadRecovery>();

            var fileSystemStoragePath = this.ModuleOptions.FileSystemStoragePath;
            Directory.CreateDirectory(fileSystemStoragePath);
        }

        /// <inheritdoc />
        public override void OnPostApplicationInitialization(ApplicationInitializationContext context)
        {
            if (!IsModuleEnabled) return;
            var app = context.GetApplicationBuilder();
            app.UseEndpoints(endpoints => endpoints.UseFileDownload());
            base.OnPostApplicationInitialization(context);
        }
    }
}
