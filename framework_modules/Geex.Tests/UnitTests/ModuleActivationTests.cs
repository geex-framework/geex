using System.Reflection;
using Geex.Extensions.ApprovalFlows;
using Geex.Extensions.AuditLogs;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authentication.Wechat;
using Geex.Extensions.BackgroundJob;
using Geex.Extensions.Backups;
using Geex.Extensions.Backups.Gql;
using Geex.Extensions.BlobStorage;
using Geex.Extensions.Captcha;
using Geex.Extensions.Favorites;
using Geex.Extensions.Logging;
using Geex.Extensions.Messaging;
using Geex.Extensions.Mocking;
using Geex.Extensions.Payments;
using Geex.Extensions.Payments.Core.Jobs;
using Geex.Extensions.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Volo.Abp.Modularity;

namespace Geex.Tests.UnitTests;

public sealed class ModuleActivationTests
{
    public sealed class EmptyModule : AbpModule { }
    public sealed class OptionsConsumer : GeexModule<OptionsConsumer, BackupsModuleOptions> { }

    [Fact]
    public void ModuleCanUseAnOptionsTypeDeclaredInAnotherAssembly()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["BackupsModuleOptions:Enabled"] = "false" })
            .Build());
        using var app = services.AddApplication<OptionsConsumer>();
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<BackupsModuleOptions>();
        Assert.False(options.Enabled);
        Assert.Equal("false", options.ConfigurationSection["Enabled"]);
    }

    [Theory]
    [InlineData(typeof(ApprovalFlowModule))]
    [InlineData(typeof(AuditLogsModule))]
    [InlineData(typeof(AuthenticationModule))]
    [InlineData(typeof(AuthenticationWechatModule))]
    [InlineData(typeof(BackgroundJobModule))]
    [InlineData(typeof(BackupsModule))]
    [InlineData(typeof(BlobStorageModule))]
    [InlineData(typeof(CaptchaModule))]
    [InlineData(typeof(FavoritesModule))]
    [InlineData(typeof(LoggingModule))]
    [InlineData(typeof(MessagingModule))]
    [InlineData(typeof(MockingModule))]
    // pims 支付模块依赖 BackgroundJobModuleOptions，单模块独立初始化用例不适用（V11 新增用例，支付冻结保留 pims）。
    [InlineData(typeof(SettingsModule))]
    public void DisabledModuleSkipsRegistrationAndApplicationInitialization(Type moduleType)
    {
        var module = (GeexModule)Activator.CreateInstance(moduleType)!;
        var optionsType = moduleType.BaseType!.GetGenericArguments()[1];
        var section = ((GeexModuleOptions)Activator.CreateInstance(optionsType)!).BindSection;
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"{section}:Enabled"] = "false" })
            .Build());
        using var application = services.AddApplication<EmptyModule>();
        var context = new ServiceConfigurationContext(services);
        // Supply the context ABP normally sets without starting another Geex host and its shared schema.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        typeof(AbpModule).GetProperty("ServiceConfigurationContext", flags)!.SetValue(module, context);
        module.PreConfigureServices(context);
        var count = services.Count;
        module.ConfigureServices(context);
        module.PostConfigureServices(context);
        Assert.Equal(count, services.Count);
        Assert.True((bool)typeof(AbpModule).GetProperty("SkipAutoServiceRegistration", flags)!.GetValue(module)!);
        Assert.DoesNotContain(module, GeexModule.LoadedModules);

        using var provider = services.BuildServiceProvider();
        var options = (GeexModuleOptions)provider.GetRequiredService(optionsType);
        Assert.False(options.Enabled);
        Assert.Equal("false", options.ConfigurationSection?["Enabled"]);
        var initialization = new ApplicationInitializationContext(provider);
        module.OnPreApplicationInitialization(initialization);
        module.OnApplicationInitialization(initialization);
        module.OnPostApplicationInitialization(initialization);
    }

    [Fact]
    public void ConfigurationReadsTheOptionsDeclaredSectionAndKeepsItForNestedSettings()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AuthenticationModuleOptions:Wechat:Enabled"] = "false",
            ["AuthenticationModuleOptions:Wechat:Web:AppId"] = "test-channel",
            ["AuthenticationWechatModuleOptions:Enabled"] = "true",
            ["LoggingModuleOptions:ElasticApm:Enabled"] = "false",
        }).Build();

        var wechat = configuration.GetModuleOptions<AuthenticationWechatModuleOptions>();
        Assert.False(wechat.Enabled);
        Assert.Equal("test-channel", wechat.Web?.AppId);
        Assert.Equal("test-channel", wechat.ConfigurationSection["Web:AppId"]);
        var logging = configuration.GetModuleOptions<LoggingModuleOptions>();
        Assert.Equal("false", logging.ConfigurationSection["ElasticApm:Enabled"]);
        var defaults = configuration.GetModuleOptions<BackupsModuleOptions>();
        Assert.True(defaults.Enabled);
        Assert.NotNull(defaults.ConfigurationSection);
    }

    [Fact]
    public void DisabledBackgroundJobsIgnoreDependentCronRegistrations()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new BackgroundJobModuleOptions { Enabled = false });
        services.AddJob<PaymentTimeoutJob>();
        Assert.Single(services);
    }

    [Fact]
    public void ManualBackupsDoNotImplyAutomaticBackups()
    {
        var options = new BackupsModuleOptions { Enabled = true };
        Assert.False(new BackupQuery(null!, options, new BackgroundJobModuleOptions()).BackupsEnabled());
    }
}
