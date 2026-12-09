using System.Linq;
using MongoDB.Bson;

namespace MongoDB.Entities.Interceptors;

internal static class RevisionSaveInterceptor
{
    internal static void InterceptOnSave(IRevisioned entity, TrackedSaveContext context)
    {
        var field = context.Type.MemberMaps.Single(map => map.MemberName == nameof(IRevisioned.Revision)).ElementName;
        var expected = (context.Original as IRevisioned)?.Revision;
        // BSON null also matches documents written before the revision field existed.
        var filter = string.IsNullOrEmpty(expected)
            ? new BsonDocument(field, new BsonDocument("$in", new BsonArray { BsonNull.Value, "" }))
            : new BsonDocument(field, expected);
        context.Revision = new RevisionUpdate(entity, field, expected, filter);
        if (context.Original != null) context.AddUpdateFilter<IRevisioned>(filter);
    }
}

internal sealed record RevisionUpdate(IRevisioned Entity, string Field, string? Expected, BsonDocument Filter);
