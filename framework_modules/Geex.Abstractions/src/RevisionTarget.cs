using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Entities;

namespace Geex;

/// <summary>A target and the opaque version returned with the reviewed data.</summary>
public sealed record RevisionTarget(string Id, string? Revision);

public static class ReviewedRevisionExtensions
{
    /// <summary>Bind an edit to the reviewed record, including legacy records that share an empty revision.</summary>
    public static void RequireRevision(this IRevisioned entity, string? id, string? revision)
    {
        if (string.IsNullOrWhiteSpace(id) || id != entity.Id) throw SelectionChanged();
        entity.RequireRevision(revision);
    }

    /// <summary>Check the incoming snapshot before applying changes. Tracked writes still check the database at commit.</summary>
    public static void RequireRevision(this IRevisioned entity, string? revision)
    {
        if (revision == null || (entity.Revision ?? "") != revision)
            throw new WriteConflictException(WriteConflictReason.RevisionChanged, "记录已变更, 请刷新后重新核对.");
    }

    public static void RequireRevisions(this IEnumerable<IRevisioned> entities, IEnumerable<RevisionTarget> targets)
    {
        var expected = new Dictionary<string, string?>();
        foreach (var target in targets)
        {
            if (string.IsNullOrWhiteSpace(target.Id) ||
                (!expected.TryAdd(target.Id, target.Revision) && expected[target.Id] != target.Revision))
                throw SelectionChanged();
        }

        foreach (var entity in entities)
        {
            if (!expected.Remove(entity.Id, out var revision)) throw SelectionChanged();
            // pims 旧调用 targets 只传 id：省略 revision 时按当前实体版本核对（保存期仍有乐观锁）。
            entity.RequireRevision(revision ?? entity.Revision ?? "");
        }
        if (expected.Count != 0) throw SelectionChanged();
    }

    public static T[] LoadReviewed<T>(this IUnitOfWork work, IReadOnlyCollection<RevisionTarget> targets)
        where T : class, IRevisioned
    {
        if (targets is not { Count: > 0 } || targets.Any(x => string.IsNullOrWhiteSpace(x?.Id)))
            throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择要办理的记录.");
        var ids = targets.Select(x => x.Id).Distinct().ToArray();
        var entities = work.Query<T>().Where(x => ids.Contains(x.Id)).ToArray();
        entities.RequireRevisions(targets);
        return entities;
    }

    public static async Task<bool> DeleteReviewedAsync<T>(this IUnitOfWork work, IReadOnlyCollection<RevisionTarget> targets,
        CancellationToken cancellation = default) where T : class, IRevisioned
    {
        cancellation.ThrowIfCancellationRequested();
        if (!work.DbContext.TryEnsureTransaction())
            throw new System.InvalidOperationException("Deleting reviewed entities requires a transaction.");
        var entities = work.LoadReviewed<T>(targets);
        await work.DbContext.DeleteAsync<T>(entities, cancellation);
        return true;
    }

    private static WriteConflictException SelectionChanged()
        => new(WriteConflictReason.SelectionChanged, "所选记录已变更, 请刷新后重新核对.");
}
