using System.Linq;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Entities.Interceptors;

namespace MongoDB.Entities;

/// <summary>Opts a tracked entity into document-level optimistic concurrency on SaveChanges.</summary>
public interface IRevisioned : IEntityBase, ITrackedSaveInterceptor
{
    string Revision { get; set; }

    ITrackedSaveInterceptor ITrackedSaveInterceptor.FrameworkSaveInterceptor => RevisionSaveInterceptor.Instance;
}

internal sealed class RevisionSaveInterceptor : ITrackedSaveInterceptor
{
    internal static readonly RevisionSaveInterceptor Instance = new();

    public Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
    {
        var entity = (IRevisioned)context.Entity;
        var field = context.Type.MemberMaps.Single(map => map.MemberName == nameof(IRevisioned.Revision)).ElementName;
        var expected = (originalValue as IRevisioned)?.Revision;
        // BSON null also matches documents written before the revision field existed.
        var filter = string.IsNullOrEmpty(expected)
            ? new BsonDocument(field, new BsonDocument("$in", new BsonArray { BsonNull.Value, "" }))
            : new BsonDocument(field, expected);
        context.Revision = new RevisionUpdate(entity, field, expected, filter);
        if (originalValue != null) context.AddUpdateFilter<IRevisioned>(filter);
        return Task.CompletedTask;
    }
}

internal sealed record RevisionUpdate(IRevisioned Entity, string Field, string? Expected, BsonDocument Filter);
