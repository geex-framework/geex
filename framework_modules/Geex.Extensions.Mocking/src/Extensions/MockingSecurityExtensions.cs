using System.Text.Json.Nodes;
using Geex.Extensions.Authentication;
using Geex.Extensions.Mocking.Core.Entities;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.Mocking;

public static class MockingSecurityExtensions
{
    public static void EnsureSuperAdmin(this ICurrentUser currentUser)
    {
        if (!currentUser.IsSuperAdmin)
        {
            throw new BusinessException(GeexExceptionType.Forbidden, message: "仅超级管理员可管理模拟规则.");
        }
    }

    // 外部渠道的回执独立于调用方的事务, 业务失败时仍可按原凭据查询.
    internal static async Task SaveMockReceipt<T>(this IUnitOfWork caller, T receipt, string? tenantCode, CancellationToken cancellationToken)
        where T : IEntityBase
    {
        using var scope = caller.ServiceProvider.CreateScope();
        using var tenant = scope.ServiceProvider.GetService<ICurrentTenant>()?.Change(tenantCode);
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        work.Attach(receipt);
        await work.SaveChanges(cancellationToken);
    }

    public static MockRule? FindMatchingRule(this IUnitOfWork uow, MockTargetEnum target, string operation, JsonNode? input)
    {
        var candidates = uow.Query<MockRule>()
            .Where(x => x.Enabled && x.Target == target && x.Operation == operation)
            .ToList();
        return MockRule.SelectBest(candidates, target, operation, input);
    }
}
