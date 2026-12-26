using Geex.Extensions.Authentication;
using Geex.Extensions.Mocking.Core.Entities;
using Geex.Extensions.Mocking.Requests;
using Geex.Gql.Types;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Mocking.Gql;

public sealed class MockingMutation : MutationExtension<MockingMutation>
{
    private readonly IUnitOfWork _uow;

    public MockingMutation(IUnitOfWork uow)
    {
        _uow = uow;
    }

    protected override void Configure(IObjectTypeDescriptor<MockingMutation> descriptor)
    {
        base.Configure(descriptor);
        descriptor.Field(x => x.CreateMockWechatAuthorization(default!)).AllowAnonymous();
        descriptor.Field(x => x.ConfirmMockWechatAuthorization(default!)).AllowAnonymous();
        descriptor.Field(x => x.ConfirmMockPaymentTransaction(default!)).AllowAnonymous();
    }

    private ICurrentUser Actor => _uow.ServiceProvider.GetRequiredService<ICurrentUser>();

    public MockRule CreateMockRule(CreateMockRuleRequest request)
    {
        Actor.EnsureSuperAdmin();
        return _uow.Create(request);
    }

    private MockRule FindRule(string id)
    {
        Actor.EnsureSuperAdmin();
        return _uow.Query<MockRule>().FirstOrDefault(x => x.Id == id)
            ?? throw new BusinessException(GeexExceptionType.NotFound, message: "Mock rule not found.");
    }

    public MockRule EditMockRule(EditMockRuleRequest request)
    {
        var rule = FindRule(request.Id);
        rule.Update(request);
        return rule;
    }

    public async Task<bool> DeleteMockRule(DeleteMockRuleRequest request)
    {
        await FindRule(request.Id).DeleteAsync();
        return true;
    }

    public MockRule SetMockRuleEnabled(SetMockRuleEnabledRequest request)
    {
        var rule = FindRule(request.Id);
        rule.SetEnabled(request.Enabled);
        return rule;
    }

    public MockWechatProfile CreateMockWechatProfile(CreateMockWechatProfileRequest request)
    {
        Actor.EnsureSuperAdmin();
        return _uow.Create(request);
    }

    public MockWechatProfile EditMockWechatProfile(EditMockWechatProfileRequest request)
    {
        Actor.EnsureSuperAdmin();
        var profile = MockWechatProfile.Find(_uow, request.Id);
        profile.Update(request);
        return profile;
    }

    public async Task<bool> DeleteMockWechatProfile(DeleteMockWechatProfileRequest request)
    {
        Actor.EnsureSuperAdmin();
        await MockWechatProfile.Find(_uow, request.Id).DeleteAsync();
        return true;
    }

    public async Task<MockWechatAuthorizationView> CreateMockWechatAuthorization(CreateMockWechatAuthorizationRequest request)
        => await _uow.Request(request);

    public async Task<MockWechatAuthorizationView> ConfirmMockWechatAuthorization(ConfirmMockWechatAuthorizationRequest request)
        => await _uow.Request(request);

    public MockPaymentTransaction ConfirmMockPaymentTransaction(ConfirmMockPaymentTransactionRequest request)
    {
        var transaction = MockPaymentTransaction.ByToken(_uow, request.Token);
        transaction.Confirm(request.Status);
        return transaction;
    }

    public async Task<bool> DeleteMockSmsMessages(string[] ids)
    {
        Actor.EnsureSuperAdmin();
        await _uow.DeleteAsync<MockSmsMessage>(ids);
        return true;
    }
}
