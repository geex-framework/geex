using Geex.Extensions.Authentication;
using Geex.Extensions.Mocking.Core.Entities;
using Geex.Extensions.Mocking.Requests;
using Geex.Gql.Types;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Extensions.Mocking.Gql;

public sealed class MockingQuery : QueryExtension<MockingQuery>
{
    private readonly IUnitOfWork _uow;
    private readonly MockingCapabilities _capabilities;

    public MockingQuery(IUnitOfWork uow, MockingCapabilities capabilities)
    {
        _uow = uow;
        _capabilities = capabilities;
    }

    protected override void Configure(IObjectTypeDescriptor<MockingQuery> descriptor)
    {
        base.Configure(descriptor);
        descriptor.Field(x => x.MockingCapabilities()).AllowAnonymous();
        descriptor.Field(x => x.MockWechatAuthorizationStatus(default!)).AllowAnonymous();
        descriptor.Field(x => x.MockWechatAuthorizeProfiles(default!)).AllowAnonymous();
        descriptor.Field(x => x.MockPaymentTransaction(default!)).AllowAnonymous();
    }

    public MockingCapabilities MockingCapabilities() => _capabilities;

    public IQueryable<MockRule> MockRules()
    {
        _uow.ServiceProvider.GetRequiredService<ICurrentUser>().EnsureSuperAdmin();
        return _uow.Query<MockRule>();
    }

    public IQueryable<MockWechatProfile> MockWechatProfiles()
    {
        _uow.ServiceProvider.GetRequiredService<ICurrentUser>().EnsureSuperAdmin();
        return _uow.Query<MockWechatProfile>();
    }

    public IQueryable<MockSmsMessage> MockSmsMessages(string? phoneNumber = null)
    {
        _uow.ServiceProvider.GetRequiredService<ICurrentUser>().EnsureSuperAdmin();
        var messages = _uow.Query<MockSmsMessage>();
        if (!string.IsNullOrWhiteSpace(phoneNumber)) messages = messages.Where(x => x.PhoneNumber == phoneNumber);
        return messages.OrderByDescending(x => x.SentAt);
    }

    public async Task<MockWechatAuthorizationView> MockWechatAuthorizationStatus(string token)
        => await _uow.Request(new GetMockWechatAuthorizationStatusRequest { Token = token });

    public async Task<List<MockWechatProfileSummary>> MockWechatAuthorizeProfiles(string token)
        => await _uow.Request(new GetMockWechatAuthorizeProfilesRequest { Token = token });

    public MockPaymentTransaction MockPaymentTransaction(string token)
        => Core.Entities.MockPaymentTransaction.ByToken(_uow, token);
}
