using System;
using Volo.Abp;

namespace MongoDB.Entities.Exceptions;

public sealed class RevisionConflictException(Type entityType, string entityId, string? expectedRevision, Exception? innerException = null)
    : UserFriendlyException("记录已被其他操作更新, 请刷新后重试.", innerException: innerException)
{
    public Type EntityType { get; } = entityType;
    public string EntityId { get; } = entityId;
    public string? ExpectedRevision { get; } = expectedRevision;
}
