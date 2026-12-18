using System.Text.Json;
using System.Text.Json.Nodes;
using Geex.Extensions.Messaging;
using Geex.Extensions.Mocking.Core.Entities;
using Geex.MultiTenant;
using Geex.Storage;

namespace Geex.Extensions.Mocking.Core.Decorators;

public class MockSmsSender : ISmsSender
{
    private readonly IUnitOfWork _uow;
    private readonly LazyService<ICurrentTenant>? _currentTenant;

    public MockSmsSender(ISmsSender inner, IUnitOfWork uow, LazyService<ICurrentTenant>? currentTenant = null)
    {
        _ = inner;
        _uow = uow;
        _currentTenant = currentTenant;
    }

    public async Task SendAsync(string phoneNumber, IReadOnlyList<string> templateParams, CancellationToken cancellationToken = default)
    {
        var input = new JsonObject
        {
            ["phoneNumber"] = phoneNumber,
            ["templateParams"] = JsonSerializer.SerializeToNode(templateParams),
        };
        var rule = _uow.FindMatchingRule(MockTargetEnum.SmsSender, nameof(SendAsync), input);

        if (rule != null) await rule.ApplyDelayAsync(cancellationToken);
        var failed = rule?.Outcome == MockOutcomeEnum.Throw;
        var tenant = _currentTenant?.Value?.Code;
        var receipt = new MockSmsMessage(phoneNumber, templateParams, tenant, !failed,
            failed ? rule!.Response?.ToJsonString() : null);
        await _uow.SaveMockReceipt(receipt, tenant, cancellationToken);
        if (failed) throw rule!.CreateThrowException();
    }
}
