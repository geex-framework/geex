using System;
using System.Linq;
using MongoDB.Bson;

namespace MongoDB.Entities.Interceptors;

internal static class RevisionSaveInterceptor
{
    internal static void InterceptOnSave(TrackedSaveContext context)
    {
        context.RevisionField = context.Type.MemberMaps.FirstOrDefault(map =>
            map.MemberName == nameof(IRevisioned.Revision) && map.MemberType == typeof(string))?.ElementName
            ?? throw new InvalidOperationException($"{context.Type.EntityType.Name} must map its Revision property to a BSON string field.");
        if (context.Original != null)
            context.AddUpdateFilter<IRevisioned>(Match(context.RevisionField, context.ExpectedRevision));
    }

    // BSON null also matches documents written before the revision field existed.
    internal static BsonDocument Match(string field, string? expected) =>
        string.IsNullOrEmpty(expected)
            ? new BsonDocument(field, new BsonDocument("$in", new BsonArray { BsonNull.Value, "" }))
            : new BsonDocument(field, expected);
}
