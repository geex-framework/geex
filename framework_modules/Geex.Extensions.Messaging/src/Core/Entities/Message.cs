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

public partial class Message : Entity<Message>, IMessage, ITenantFilteredEntity, ISaveIntercepted, IRevisioned
{
    [HotChocolate.GraphQLIgnore]
    public string Revision { get; set; } = "";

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

    public Message(string text, IMessageContent content = default,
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

    private ILogger<Message> Logger => ServiceProvider.GetService<ILogger<Message>>();
    public IMessageContent Content { get; private set; }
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

    internal string[] Distribute(string[] distinctUserIds)
    {
        var existingByUserId = Distributions
            .Where(x => distinctUserIds.Contains(x.ToUserId))
            .ToDictionary(x => x.ToUserId);

        foreach (var userId in distinctUserIds)
        {
            if (existingByUserId.TryGetValue(userId, out var distribution))
                distribution.IsRead = false;
            else
            {
                var created = DbContext.Attach(new MessageDistribution(Id, userId));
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
            .Find(DbContext.Session, filter.Where(TenantScope.For<MessageDistribution>(TenantCode))
                & filter.Eq(d => d.MessageId, Id) & filter.In(d => d.ToUserId, pending))
            .Project(d => d.ToUserId).ToListAsync();
        foreach (var userId in delivered) DbContext.Detach(_pendingDeliveries[userId]);
        // 已提交的并发首投无需写入. 真正新增的投递必须和正文删除竞争同一行.
        if (pending.Except(delivered).Any()) this.MarkRevisionChanged();
    }

    /// <summary>
    ///     标记当前消息针对特定用户已读
    /// </summary>
    /// <param name="userId"></param>
    public void MarkAsRead(string userId)
    {
        var userDistribution = Distributions.FirstOrDefault(x => x.ToUserId == userId);
        if (userDistribution != default)
            userDistribution.IsRead = true;
        else
            Logger.LogWarning("试图标记不存在的消息分配记录已读.");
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
        if (request.Severity is { HasValue: true, Value: null } ||
            request.MessageType is { HasValue: true, Value: null })
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "消息级别/类型不能为空.");
        if (request.Text.HasValue) Title = RequireTitle(request.Text.Value!);
        if (request.Severity is { HasValue: true, Value: MessageSeverityType severity }) Severity = severity;
        if (request.MessageType is { HasValue: true, Value: MessageType type }) MessageType = type;
    }
}
