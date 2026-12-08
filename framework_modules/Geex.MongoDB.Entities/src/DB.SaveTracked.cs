using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities.Core.Comparers;
using MongoDB.Entities.Exceptions;

namespace MongoDB.Entities;

public static partial class DB
{
    internal sealed record RevisionWrite(IRevisioned Entity, CacheInfo Type, string? ExpectedRevision, BsonDiffResult? Changes);

    internal static ILookup<Type, RevisionWrite> PrepareRevisionWrites(DbContext context)
    {
        var writes = new List<RevisionWrite>();
        foreach (var group in context.MemoryDataCache.TypedCacheDictionary.Values)
        {
            foreach (var entity in group.Values.OfType<IRevisioned>())
            {
                var type = GetCacheInfo(entity.GetType());
                context.DbDataCache[type.RootEntityType].TryGetValue(entity.Id, out var original);
                if (original == null && entity.ModifiedOn != default)
                    throw new InvalidOperationException($"Load {type.EntityType.Name} [{entity.Id}] in this unit of work before editing it.");
                var changes = original == null ? null
                    : BsonDataDiffer.DiffEntity(type, original, entity, BsonDiffMode.Full, type.MemberMapsWithoutSpecial);
                if (changes?.AreEqual == true) continue;
                if (!context.Session.IsInTransaction)
                    throw new InvalidOperationException("Saving changes to revisioned entities requires a MongoDB transaction.");
                writes.Add(new(entity, type, (original as IRevisioned)?.Revision, changes));
            }
        }
        return writes.ToLookup(write => write.Type.RootEntityType);
    }

    internal static async Task<IBulkWriteResult> SaveTrackedAsync<T>(IEnumerable<IEntityBase> tracked,
        IEnumerable<RevisionWrite> revisions, DbContext context, CancellationToken cancellation) where T : IEntityBase
    {
        var ordinary = tracked.Cast<T>().Where(entity => entity is not IRevisioned);
        var result = await SaveBatchAsync(ordinary, context, cancellation, runInterceptors: false);
        long inserted = 0, updated = 0;
        foreach (var write in revisions)
        {
            var entity = (T)write.Entity;
            if (write.Changes == null)
            {
                write.Entity.Revision = Guid.NewGuid().ToString("N");
                entity.ModifiedOn = DateTimeOffset.Now;
                await context.Collection<T>().InsertOneAsync(context.Session, entity, cancellationToken: cancellation);
                inserted++;
            }
            else
            {
                await UpdateRevisionedAsync(context, entity, write, cancellation);
                updated++;
            }
            context.UpdateDbDataCache(entity);
        }
        result.AddRevisionWrites(inserted, updated);
        return result;
    }

    private static async Task UpdateRevisionedAsync<T>(DbContext context, T entity, RevisionWrite write,
        CancellationToken cancellation) where T : IEntityBase
    {
        var type = write.Type;
        var revisionField = type.MemberMaps.Single(map => map.MemberName == nameof(IRevisioned.Revision)).ElementName;
        var expected = write.ExpectedRevision;
        var filter = Builders<T>.Filter;
        // Equality to BSON null also matches older documents without a revision field.
        var matchesRevision = string.IsNullOrEmpty(expected)
            ? filter.In<string?>(revisionField, [null, ""])
            : filter.Eq(revisionField, expected);
        var revision = Guid.NewGuid().ToString("N");
        var modifiedOn = DateTimeOffset.Now;
        var document = entity.ToBsonDocument(type.EntityType);
        var set = new BsonDocument();
        var unset = new BsonDocument();
        foreach (var field in write.Changes!.Differences.Keys)
        {
            if (field == revisionField) continue;
            if (document.TryGetValue(field, out var value)) set[field] = value;
            else unset[field] = 1;
        }
        set[revisionField] = revision;
        var update = new BsonDocument("$set", set);
        if (unset.ElementCount > 0) update["$unset"] = unset;

        UpdateResult result;
        try
        {
            result = await context.Collection<T>().UpdateOneAsync(context.Session,
                filter.Eq(e => e.Id, entity.Id) & matchesRevision,
                Builders<T>.Update.Combine(update, Builders<T>.Update.Set(e => e.ModifiedOn, modifiedOn)),
                new UpdateOptions { IsUpsert = false }, cancellation);
        }
        catch (MongoException error) when (error is MongoCommandException { Code: 112 }
            or MongoWriteException { WriteError.Code: 112 })
        {
            throw new RevisionConflictException(type.EntityType, entity.Id, expected, error);
        }
        if (result.MatchedCount != 1) throw new RevisionConflictException(type.EntityType, entity.Id, expected);
        write.Entity.Revision = revision;
        entity.ModifiedOn = modifiedOn;
    }
}
