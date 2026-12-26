using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Messaging;
using Geex.Extensions.Messaging.Core.Sms;
using Geex.Extensions.Mocking.Gql;
using Microsoft.Extensions.Configuration;
using Volo.Abp;
using Volo.Abp.Modularity;
using Geex.Extensions.Mocking;
using Geex.Extensions.Mocking.Core.Decorators;
using Geex.Extensions.Mocking.Core.Entities;
using Geex.Extensions.Mocking.Requests;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class MockingTransactionTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CapabilitiesReflectOnlyDecoratedChannels(bool registerSms)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["MockingModuleOptions:Enabled"] = "true" }).Build());
        using var application = services.AddApplication<UnitTests.ModuleActivationTests.EmptyModule>();
        var context = new ServiceConfigurationContext(services);
        var module = new MockingModule();
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        typeof(AbpModule).GetProperty("ServiceConfigurationContext", flags)!.SetValue(module, context);
        module.PreConfigureServices(context);
        // 只装配渠道服务, 避免第二次向共享测试宿主注册 Schema.
        typeof(MockingModule).GetMethod("ConfigureModuleServices", flags)!.Invoke(module, [context]);
        services.AddSingleton(ScopedService.GetRequiredService<IUnitOfWork>());
        if (registerSms) services.AddTransient<ISmsSender, VirtualSmsSender>();
        module.PostConfigureServices(context);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var capabilities = ActivatorUtilities.CreateInstance<MockingQuery>(scope.ServiceProvider).MockingCapabilities();
        capabilities.Enabled.ShouldBeTrue();
        capabilities.Management.ShouldBeTrue();
        capabilities.Sms.ShouldBe(registerSms);
        capabilities.WechatWeb.ShouldBeFalse();
        capabilities.Payments.ShouldBeFalse();
        if (registerSms) scope.ServiceProvider.GetRequiredService<ISmsSender>().ShouldBeOfType<MockSmsSender>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RuleWritesBelongToTheCallingUnitOfWork(bool delete)
    {
        var name = $"rule_{ObjectId.GenerateNewId()}";
        string id;
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var actor = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        using var login = actor.Change(GeexConstants.SuperAdminId);
        var mutation = new MockingMutation(work);
        if (delete)
        {
            id = work.Attach(new MockRule(name, MockTargetEnum.SmsSender, name, MockOutcomeEnum.Return)).Id;
            await work.SaveChanges();
            await mutation.DeleteMockRule(new DeleteMockRuleRequest { Id = id });
        }
        else
        {
            id = mutation.CreateMockRule(new CreateMockRuleRequest
            {
                Name = name, Target = MockTargetEnum.SmsSender, Operation = name
            }).Id;
        }

        bool Exists()
        {
            using var check = RootService.CreateScope();
            return check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<MockRule>().Any(x => x.Id == id);
        }

        Exists().ShouldBe(delete);
        await work.SaveChanges();
        Exists().ShouldBe(!delete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SmsReceiptIsIndependentOfTheCallingUnitOfWork(bool fail)
    {
        const string reason = "模拟短信发送失败.";
        var phone = $"sms_{ObjectId.GenerateNewId()}";
        using var scope = RootService.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        if (fail)
        {
            work.Attach(new MockRule(phone, MockTargetEnum.SmsSender, "SendAsync", MockOutcomeEnum.Throw,
                new System.Text.Json.Nodes.JsonObject { ["phoneNumber"] = phone }, response: reason));
            await work.SaveChanges();
        }
        var org = work.Attach(new Org(phone, "未提交"));
        var sender = new MockSmsSender(scope.ServiceProvider.GetRequiredService<ISmsSender>(), work);
        if (fail)
        {
            var failure = await Should.ThrowAsync<BusinessException>(() => sender.SendAsync(phone, ["123456"]));
            failure.Message.ShouldBe(reason);
        }
        else await sender.SendAsync(phone, ["123456"]);

        using var check = RootService.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var receipt = reader.Query<MockSmsMessage>().Single(x => x.PhoneNumber == phone);
        receipt.Success.ShouldBe(!fail);
        receipt.ErrorMessage.ShouldBe(fail ? reason : null);
        reader.Query<Org>().Any(x => x.Id == org.Id).ShouldBeFalse();
    }
}
