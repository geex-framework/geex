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
using MongoDB.Driver;
using MongoDB.Entities.Exceptions;
using Shouldly;

namespace Geex.Tests.FeatureTests;

[Collection(nameof(TestsCollection))]
public sealed class MockingTransactionTests(TestApplicationFactory factory) : TestsBase(factory)
{
    [Theory]
    [InlineData("editRule")]
    [InlineData("enableRule")]
    [InlineData("deleteRule")]
    [InlineData("editProfile")]
    [InlineData("deleteProfile")]
    public async Task StaleManagementWriteCannotUndoDisable(string action)
    {
        var key = ObjectId.GenerateNewId().ToString();
        var setup = ScopedService.GetRequiredService<IUnitOfWork>();
        var rule = setup.Attach(new MockRule(key, MockTargetEnum.SmsSender, key, MockOutcomeEnum.Return));
        var profile = setup.Attach(new MockWechatProfile(key, key));
        await setup.SaveChanges();

        using (var competing = RootService.CreateScope())
        {
            var work = competing.ServiceProvider.GetRequiredService<IUnitOfWork>();
            work.Query<MockRule>().Single(x => x.Id == rule.Id).SetEnabled(false, rule.Revision);
            work.Query<MockWechatProfile>().Single(x => x.Id == profile.Id).SetEnabled(false, profile.Revision);
            await work.SaveChanges();
        }

        using var writer = RootService.CreateScope();
        using var login = writer.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
        var command = writer.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var mutation = new MockingMutation(command);
        var failure = await Should.ThrowAsync<WriteConflictException>(async () =>
        {
            switch (action)
            {
                case "editRule":
                    mutation.EditMockRule(new EditMockRuleRequest
                    {
                        Id = rule.Id, Revision = rule.Revision, Name = "edited", Operation = key, Target = rule.Target, Enabled = rule.Enabled
                    });
                    break;
                case "enableRule":
                    mutation.SetMockRuleEnabled(new SetMockRuleEnabledRequest { Id = rule.Id, Revision = rule.Revision, Enabled = true });
                    break;
                case "deleteRule":
                    await mutation.DeleteMockRule(new RevisionTarget(rule.Id, rule.Revision));
                    break;
                case "editProfile":
                    mutation.EditMockWechatProfile(new EditMockWechatProfileRequest
                    {
                        Id = profile.Id, Revision = profile.Revision, OpenId = key, Nickname = "edited", Enabled = profile.Enabled
                    });
                    break;
                case "deleteProfile":
                    await mutation.DeleteMockWechatProfile(new RevisionTarget(profile.Id, profile.Revision));
                    break;
            }
        });
        failure.Reason.ShouldBe(WriteConflictReason.RevisionChanged);
        using var check = RootService.CreateScope();
        var read = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        read.Query<MockRule>().Single(x => x.Id == rule.Id).Enabled.ShouldBeFalse();
        read.Query<MockWechatProfile>().Single(x => x.Id == profile.Id).Enabled.ShouldBeFalse();
    }

    [Fact]
    public async Task LegacyRecordsRequireTheirEmptyRevisionAndIssueANewOneOnEdit()
    {
        var key = ObjectId.GenerateNewId().ToString();
        var setup = ScopedService.GetRequiredService<IUnitOfWork>();
        var rule = setup.Attach(new MockRule(key, MockTargetEnum.SmsSender, key, MockOutcomeEnum.Return));
        var profile = setup.Attach(new MockWechatProfile(key, key));
        await setup.SaveChanges();
        await setup.DbContext.Collection<MockRule>().UpdateOneAsync(x => x.Id == rule.Id, Builders<MockRule>.Update.Unset(x => x.Revision));
        await setup.DbContext.Collection<MockWechatProfile>().UpdateOneAsync(x => x.Id == profile.Id,
            Builders<MockWechatProfile>.Update.Set(x => x.Revision, null!));

        using (var writer = RootService.CreateScope())
        {
            var work = writer.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var login = writer.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
            var mutation = new MockingMutation(work);
            var oldRule = work.Query<MockRule>().Single(x => x.Id == rule.Id);
            var oldProfile = work.Query<MockWechatProfile>().Single(x => x.Id == profile.Id);
            oldRule.Revision.ShouldBe("");
            oldProfile.Revision.ShouldBe("");
            Should.Throw<WriteConflictException>(() => oldRule.SetEnabled(false, null!));
            Should.Throw<WriteConflictException>(() => oldProfile.SetEnabled(false, null!));
            mutation.EditMockRule(new EditMockRuleRequest
            {
                Id = rule.Id, Revision = oldRule.Revision, Name = "edited", Operation = key, Target = rule.Target
            });
            mutation.EditMockWechatProfile(new EditMockWechatProfileRequest
            {
                Id = profile.Id, Revision = oldProfile.Revision, OpenId = key, Nickname = "edited"
            });
            await work.SaveChanges();
        }

        using var check = RootService.CreateScope();
        var read = check.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var savedRule = read.Query<MockRule>().Single(x => x.Id == rule.Id);
        var savedProfile = read.Query<MockWechatProfile>().Single(x => x.Id == profile.Id);
        savedRule.Name.ShouldBe("edited");
        savedProfile.Nickname.ShouldBe("edited");
        savedRule.Revision.ShouldNotBeNullOrEmpty();
        savedProfile.Revision.ShouldNotBeNullOrEmpty();
        Should.Throw<WriteConflictException>(() => savedRule.SetEnabled(false, ""));
        Should.Throw<WriteConflictException>(() => savedProfile.SetEnabled(false, ""));
    }

    [Fact]
    public async Task RuleEditRechecksRevisionAtCommitAfterConcurrentDisable()
    {
        var key = ObjectId.GenerateNewId().ToString();
        var work = ScopedService.GetRequiredService<IUnitOfWork>();
        var rule = work.Attach(new MockRule(key, MockTargetEnum.SmsSender, key, MockOutcomeEnum.Return));
        await work.SaveChanges();
        rule.Update(new EditMockRuleRequest { Id = rule.Id, Revision = rule.Revision, Name = "edited", Target = rule.Target, Operation = key });

        using (var winner = RootService.CreateScope())
        {
            using var login = winner.ServiceProvider.GetRequiredService<ICurrentUser>().Change(GeexConstants.SuperAdminId);
            var writer = winner.ServiceProvider.GetRequiredService<IUnitOfWork>();
            new MockingMutation(writer).SetMockRuleEnabled(new SetMockRuleEnabledRequest
            {
                Id = rule.Id, Revision = rule.Revision, Enabled = false
            });
            await writer.SaveChanges();
        }
        var conflict = await Should.ThrowAsync<RevisionConflictException>(() => work.SaveChanges());
        conflict.EntityId.ShouldBe(rule.Id);
        using var check = RootService.CreateScope();
        var saved = check.ServiceProvider.GetRequiredService<IUnitOfWork>().Query<MockRule>().Single(x => x.Id == rule.Id);
        saved.Name.ShouldBe(key);
        saved.Enabled.ShouldBeFalse();
    }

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
            var rule = work.Attach(new MockRule(name, MockTargetEnum.SmsSender, name, MockOutcomeEnum.Return));
            id = rule.Id;
            await work.SaveChanges();
            await mutation.DeleteMockRule(new RevisionTarget(id, rule.Revision));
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
