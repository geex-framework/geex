using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Messaging.Core.Entities;
using Geex.Extensions.Messaging.Requests;
using Geex.MultiTenant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Entities;

namespace Geex.Extensions.Messaging.Core;

internal static class MessageAccess
{
    internal static async Task<IQueryable<Message>> ManageableMessages(this IUnitOfWork work)
    {
        var user = work.ServiceProvider.GetRequiredService<ICurrentUser>();
        // 管理视图显式租户限定：pims 消息实体无全局租户过滤器，管理口径与 V11 一致（公共消息仅宿主可管理）。
        // Message 不实现 ITenantFilteredEntity，不能用 InTenant 泛型约束，按 TenantScope.For 同义谓词展开。
        var tenant = work.ServiceProvider.GetService<ICurrentTenant>()?.Code;
        var messages = string.IsNullOrEmpty(tenant)
            ? work.Query<Message>().Where(x => string.IsNullOrEmpty(x.TenantCode))
            : work.Query<Message>().Where(x => x.TenantCode == tenant);
        var id = string.IsNullOrEmpty(user.UserId) ? null : user.UserId;
        // AddMediatR 按底层接口注册处理器, 消息模块也可在未装配授权模块的宿主中使用.
        if (user.IsSuperAdmin || id != null && work.ServiceProvider.GetRequiredService<IServiceProviderIsService>()
                .IsService(typeof(MediatR.IRequestHandler<CheckSubjectPermissionRequest, bool>)) &&
            await work.Request(new CheckSubjectPermissionRequest(id, MessagingPermission.Manage)))
            return messages;
        return messages.Where(message => message.FromUserId == id);
    }

    internal static async Task<Message> RequireManagedMessage(this IUnitOfWork work, string id)
        => (await work.ManageableMessages()).FirstOrDefault(message => message.Id == id)
           ?? throw new BusinessException(GeexExceptionType.NotFound, message: "消息不存在或不可访问.");

    internal static async Task WithdrawDeliveriesAsync(this IUnitOfWork work, DeleteMessageDistributionsRequest request,
        bool requireManagement, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inTransaction = work.DbContext.TryEnsureTransaction();
        // 不支持事务时, 管理入口也应先拒绝不可访问的消息.
        var managed = requireManagement ? await work.RequireManagedMessage(request.MessageId) : null;
        if (!inTransaction)
            throw new InvalidOperationException("Withdrawing deliveries requires a transaction.");
        var message = managed ?? work.Query<Message>().SingleOrDefault(x => x.Id == request.MessageId);
        if (message == null || (message.Revision ?? "") != request.Revision) throw SelectionChanged();
        var deliveries = work.Query<MessageDistribution>()
            .Where(x => x.MessageId == request.MessageId && request.UserIds.Contains(x.ToUserId)).ToList();
        if (!request.UserIds.ToHashSet().SetEquals(deliveries.Select(x => x.ToUserId))) throw SelectionChanged();
        // 待提交的首投只需取消. 本地已读修改可能遮住其他事务已撤回的记录.
        var persisted = deliveries.Count(row => work.DbContext.DbDataCache.Get<MessageDistribution>(row.Id) != null);
        try
        {
            if (await work.DbContext.DeleteAsync<MessageDistribution>(deliveries, cancellationToken) != persisted)
                throw SelectionChanged();
            if (persisted > 0) message.MarkRevisionChanged();
        }
        catch
        {
            await work.DbContext.AbortTransactionAsync(CancellationToken.None);
            throw;
        }

        static WriteConflictException SelectionChanged() =>
            new(WriteConflictReason.SelectionChanged, "投递已变更, 请刷新后重新选择收件人.");
    }
}
