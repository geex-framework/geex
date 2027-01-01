using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Geex.Extensions.Messaging.Requests;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.MultiTenant;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Entities.Interceptors;

namespace Geex.Extensions.Messaging.Core.Entities;

// pims 口径：消息不实现 ITenantFilteredEntity——避免全局租户过滤器把公共消息（TenantCode 空）提前过滤。
// 可见性由 MessageHandler 的公共放行条件（null || "" || 本租户）与 MessageDistribution.ToUserId 按人隔离保证。
public partial class Message : Entity<Message>, IMessage, ISaveIntercepted, IRevisioned, IAttachIntercepted
{
    public string Revision { get; set => field = value ?? ""; } = "";

    // Attach 时按当前上下文打租户标签（替代 V11 ITenantFilteredEntity 的挂接打标，但不启用全局过滤）：
    // 直接 new Message()+Attach 的宿主内部消息与 CreateMessageRequest 路径口径一致（宿主/公共为空串）。
    void IAttachIntercepted.InterceptOnAttached()
    {
        if (ModifiedOn != default) return;
        TenantCode ??= DbContext.ServiceProvider.GetService<ICurrentTenant>()?.Code ?? string.Empty;
    }

    private readonly Dictionary<string, MessageDistribution> _pendingDeliveries = [];

    protected Message()
    {
    }

    public Message(string text, MessageSeverityType severity = MessageSeverityType.Info, JsonNode? meta = null)
        : this()
    {
        Title = RequireTitle(text);
        Severity = severity;
        MessageType = MessageType.Notification;
        Meta = meta;
    }

    public Message(string text, IMessageContent? content = default,
        MessageSeverityType severity = MessageSeverityType.Info, JsonNode? meta = null) : this(text, severity, meta)
    {
        Content = content;
        MessageType = content switch
        {
            ToDoContent => MessageType.Todo,
            InteractContent => MessageType.Interact,
            _ => MessageType.Notification
        };
    }

    public virtual IQueryable<MessageDistribution> Distributions =>
        DbContext.Query<MessageDistribution>().Where(x => x.MessageId == Id);

    public IMessageContent? Content { get; private set; }
    public string? FromUserId { get; internal init; }

    public MessageType MessageType { get; set; }
    public MessageSeverityType Severity { get; set; }
    public DateTimeOffset Time => CreatedOn;
    public string Title { get; set; }
    public JsonNode? Meta { get; set; }
    public IList<string> ToUserIds => Distributions.ToList().Select(x => x.ToUserId).ToList();
    public string? TenantCode { get; set; }

    public override async Task<long> DeleteAsync(CancellationToken cancellation = default)
    {
        var work = Uow ?? throw new InvalidOperationException("Load the message in the current unit of work before deleting it.");
        // The body owns the revision. Claim it before staging any delivery removals.
        var count = await base.DeleteAsync(cancellation);
        try
        {
            await work.DeleteAsync<MessageDistribution>(x => x.MessageId == Id, cancellation);
            return count;
        }
        catch
        {
            await work.DbContext.AbortTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    public Task<Message> DistributeAsync(params string[] userIds)
    {
        if (userIds is { Length: > 0 }) Distribute(userIds.Distinct().ToArray());
        return Task.FromResult(this);
    }

    internal void SendTo(string[] distinctUserIds)
    {
        // ClientNotify 将空名单视为广播, 定向消息只通知本批提交后仍然有效的投递.
        if (distinctUserIds.Length == 0) return;
        var work = Uow;
        var deliveryIds = Distribute(distinctUserIds);
        work.DbContext.AfterSave(new object(), async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var filter = Builders<MessageDistribution>.Filter;
                var committed = await work.DbContext.Collection<MessageDistribution>()
                    .Find(DeliveryTenantScope(filter)
                        & filter.Eq(row => row.MessageId, Id)
                        & filter.In(row => row.Id, deliveryIds))
                    .Project(row => row.ToUserId).ToListAsync(timeout.Token);
                if (committed.Count > 0)
                    await work.ClientNotify(new NewMessageClientNotify(this), timeout.Token, committed.Distinct().ToArray());
            }
            catch (Exception exception)
            {
                work.ServiceProvider.GetService<ILogger<Message>>()?.LogWarning(
                    exception, "Message {MessageId} saved but realtime delivery failed.", Id);
            }
        });
    }

    // MongoDB LINQ2 不支持 ?? 合并翻译，空租户匹配用 string.IsNullOrEmpty 谓词（同 TenantScope.For 口径）。
    private FilterDefinition<MessageDistribution> DeliveryTenantScope(FilterDefinitionBuilder<MessageDistribution> filter)
        => string.IsNullOrEmpty(TenantCode)
            ? filter.Where(d => string.IsNullOrEmpty(d.TenantCode))
            : filter.Eq(d => d.TenantCode, TenantCode);

    private string[] Distribute(string[] distinctUserIds)
    {
        RequireTracked(Uow);
        var existingByUserId = Distributions
            .Where(x => distinctUserIds.Contains(x.ToUserId))
            .ToDictionary(x => x.ToUserId);

        foreach (var userId in distinctUserIds)
        {
            if (existingByUserId.TryGetValue(userId, out var distribution))
            {
                distribution.Redeliver();
                this.MarkRevisionChanged();
            }
            else
            {
                // 投递行继承正文租户标签（空串表示公共消息），保证 SendTo 提交后按 TenantScope.For(TenantCode) 回查一致。
                var created = DbContext.Attach(new MessageDistribution(Id, userId) { TenantCode = TenantCode ?? string.Empty });
                existingByUserId.Add(userId, created);
                _pendingDeliveries[userId] = created;
            }
        }
        return existingByUserId.Values.Select(d => d.Id).ToArray();
    }

    async Task ISaveIntercepted.InterceptOnSave(IEntityBase originalValue)
    {
        if (originalValue == null || _pendingDeliveries.Count == 0) return;
        var pending = _pendingDeliveries.Values.Where(d => d.ModifiedOn == default && ReferenceEquals(((IEntityBase)d).DbContext, DbContext))
            .Select(d => d.ToUserId).ToArray();
        if (pending.Length == 0) return;

        // 并发首投若已提交, 沿用已有投递及其已读状态. 两个事务同时首投由唯一索引裁决.
        var filter = Builders<MessageDistribution>.Filter;
        var delivered = await DbContext.Collection<MessageDistribution>()
            .Find(DbContext.Session, DeliveryTenantScope(filter)
                & filter.Eq(d => d.MessageId, Id) & filter.In(d => d.ToUserId, pending))
            .Project(d => d.ToUserId).ToListAsync();
        foreach (var userId in delivered) DbContext.Detach(_pendingDeliveries[userId]);
        // 已提交的并发首投无需写入. 真正新增的投递必须和正文删除竞争同一行.
        if (pending.Except(delivered).Any()) this.MarkRevisionChanged();
    }

    private static string RequireTitle(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "消息标题不能为空.");
        return text;
    }

    [HotChocolate.GraphQLIgnore]
    public void Edit(EditMessageRequest request)
    {
        this.RequireRevision(request.Id, request.Revision ?? this.Revision ?? "");
        if (request.Severity is { HasValue: true, Value: null } ||
            request.MessageType is { HasValue: true, Value: null })
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "消息级别/类型不能为空.");
        if (request.Text.HasValue) Title = RequireTitle(request.Text.Value!);
        if (request.Severity is { HasValue: true, Value: MessageSeverityType severity }) Severity = severity;
        if (request.MessageType is { HasValue: true, Value: MessageType type }) MessageType = type;
    }
}
