using Geex.Common;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Wechat;
using Geex.Extensions.Authentication.Wechat.Core;
using Geex.Extensions.Backups;
using Geex.Extensions.BackgroundJob;
using Geex.Extensions.Captcha;
using Geex.Extensions.Captcha.Abstractions;
using Geex.Extensions.Identity;
using Geex.Extensions.Messaging;
using Geex.Extensions.Mocking;
using Geex.Extensions.MultiTenant;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Jobs;
using Geex.Tests.FeatureTests;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Modularity;

namespace Geex.Tests;

[DependsOn(typeof(GeexCoreModule),
    typeof(GeexCommonModule),
    typeof(MultiTenantModule),
    typeof(ApprovalFlowModule),
    typeof(BackupsModule),
    typeof(PaymentsModule),
    typeof(MockingModule),
    typeof(CaptchaModule),
    typeof(AuthenticationWechatModule))]
public class TestModule : GeexEntryModule<TestModule>
{
    public override void OnApplicationInitialization(ApplicationInitializationContext context)
    {
        Console.WriteLine(Env.EnvironmentName);
        base.OnApplicationInitialization(context);
    }

    public override void OnPostApplicationInitialization(ApplicationInitializationContext context)
    {
        context.GetApplicationBuilder().UseEndpoints(endpoints =>
        {
            endpoints.MapGet("/test/default-access", () => Results.Ok());
            endpoints.MapGet("/test/query-users", () => Results.Ok())
                .RequireAuthorization(IdentityPermission.UserPermission.Query.Value);
        });
        base.OnPostApplicationInitialization(context);
    }

    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        var builder = this.SchemaBuilder;
        context.Services.AddSingleton<IRequestExecutorBuilder>((sp) => builder);
        context.Services.AddSingleton<ISchema>((sp) => builder.BuildSchemaAsync().GetAwaiter().GetResult());
        context.Services.AddJob<TestStatefulCronJob>("* * * * * *");
        // Payment tests run each expiry sweep explicitly. Keep the scheduler from claiming the same payments.
        if (context.Services.GetSingletonInstance<BackgroundJobModuleOptions>().CronEnabled &&
            context.Services.GetSingletonInstance<PaymentsModuleOptions>().Enabled)
        {
            var expiry = context.Services.Single(service => service.ServiceType == typeof(IHostedService) &&
                service.ImplementationFactory is Func<IServiceProvider, PaymentTimeoutJob>);
            context.Services.Remove(expiry);
        }

        context.Services.AddScoped<IDirectApprovalRule<FlowSubmitTestEntity>, FlowSubmitGateTests.DirectRule<FlowSubmitTestEntity>>();
        context.Services.AddScoped<IDirectApprovalRule<IFlowSubmitTestEntity>, FlowSubmitGateTests.DirectRule<IFlowSubmitTestEntity>>();
        context.Services.AddScoped<ILoginProvider, TestLoginProvider>();
        context.Services.AddScoped<IUserSessionGuard, BeforeSessionStart>();
        context.Services.AddCaptchaPurpose(TestPurposes.ConfirmOrder, CaptchaProvider.Sms);
        context.Services.AddCaptchaPurpose(TestPurposes.CancelOrder, CaptchaProvider.Sms);
        context.Services.AddCaptchaPurpose(TestPurposes.Export, CaptchaProvider.Image);
        context.Services.DecorateRegistered<ISmsSender>((_, inner) => new TestSmsSender(inner));
        _ = TestLoginProviders.TestExternal;

        context.Services.RemoveAll<IWechatApiClient>();
        context.Services.AddSingleton<IWechatApiClient, FakeWechatApiClient>();

        base.ConfigureServices(context);
    }
}
