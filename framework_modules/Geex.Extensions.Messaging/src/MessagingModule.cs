using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Core.Handlers;
using Geex.Extensions.Messaging.Core.Sms;
using Geex.Extensions.Messaging.Gql;
using Geex.Extensions.Settings;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using MongoDB.Entities;
using System;
using Volo.Abp;
using Volo.Abp.Modularity;

namespace Geex.Extensions.Messaging
{
    [DependsOn(typeof(GeexCoreModule), typeof(SettingsModule), typeof(AuthenticationModule))]
    public class MessagingModule : GeexModule<MessagingModule, MessagingModuleOptions>
    {
        protected override string ClientModuleName => ModuleDisplayName;

        public override void OnPreApplicationInitialization(ApplicationInitializationContext context)
        {
            if (!IsModuleEnabled) return;
            base.OnPreApplicationInitialization(context);
            if (DB.Collection<MessageDistribution>().Find(Builders<MessageDistribution>.Filter.Eq(x => x.TenantCode, null)).Any())
                throw new InvalidOperationException("投递记录存在缺失或为 null 的 TenantCode. 请先核实租户归属并将宿主投递的 TenantCode 统一为空串.");
        }

        protected override void ConfigureModuleServices(ServiceConfigurationContext context)
        {
            SchemaBuilder.AddErrorFilter<DeliveryErrorFilter>();
            context.Services.AddScoped<Geex.Storage.IRevisionChangePublisher, Core.RevisionChangePublisher>();
            context.Services.AddTransient<TencentCloudSmsCredentialsProvider>();
            context.Services.AddTransient<SmsHandler>();
            context.Services.AddTransient<ISmsSender>(sp =>
            {
                var options = sp.GetRequiredService<MessagingModuleOptions>();
                return options.UseVirtualSms
                    ? new VirtualSmsSender()
                    : new TencentCloudSmsSender(sp.GetRequiredService<TencentCloudSmsCredentialsProvider>());
            });
        }
    }
}
