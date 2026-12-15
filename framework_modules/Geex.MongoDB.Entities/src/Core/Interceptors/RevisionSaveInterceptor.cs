using System;
using MongoDB.Bson;

namespace MongoDB.Entities.Interceptors;

internal static class RevisionSaveInterceptor
{
    internal static void InterceptOnSave(TrackedSaveContext context, string revisionField, bool inTransaction)
    {
        if (!inTransaction)
            throw new InvalidOperationException("Saving changes to revisioned entities requires a MongoDB transaction.");
        if (context.Original != null)
            context.AddUpdateFilter<IRevisioned>(Match(revisionField, context.ExpectedRevision));
    }

    // BSON null also matches documents written before the revision field existed.
    internal static BsonDocument Match(string field, string? expected) =>
        string.IsNullOrEmpty(expected)
            ? new BsonDocument(field, new BsonDocument("$in", new BsonArray { BsonNull.Value, "" }))
            : new BsonDocument(field, expected);
}
