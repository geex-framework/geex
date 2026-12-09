using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities.Core.Comparers;
using MongoDB.Entities.Exceptions;
using MongoDB.Entities.Interceptors;

namespace MongoDB.Entities;

public static partial class DB
{
    internal static async Task<IBulkWriteResult> SaveTrackedAsync<T>(IEnumerable<IEntityBase> tracked,
        Dictionary<IEntityBase, TrackedSaveContext> writes, DbContext context, CancellationToken cancellation) where T : IEntityBase
    {
        if (writes.Count == 0) return await SaveBatchAsync(tracked.Cast<T>(), context, cancellation, runInterceptors: false);
        var ordinary = new List<T>();
        var conditional = new List<TrackedSaveContext>();
        foreach (var entity in tracked)
        {
            if (!writes.TryGetValue(entity, out var write)) ordinary.Add((T)entity);
            else if (write.Changes?.AreEqual != true) conditional.Add(write);
        }
        var result = await SaveBatchAsync(ordinary, context, cancellation, runInterceptors: false);
        long inserted = 0, matched = 0, modified = 0;
        foreach (var save in conditional)
        {
            var entity = (T)save.Entity;
            if (save.Changes == null)
            {
                await InsertConditionalAsync(context, entity, save.Revision, cancellation);
                inserted++;
            }
            else
            {
                if (save.Revision == null)
                    await CheckChanges(save.Type.ToTyped<T>(), context, save.Original!, entity, save.Type.MemberMapsWithoutSpecial, save.Changes);
                var update = await UpdateConditionalAsync(context, entity, save, save.Changes, cancellation);
                matched += update.MatchedCount;
                modified += update.ModifiedCount;
            }
            context.UpdateDbDataCache(entity);
        }
        result.AddConditionalWrites(inserted, matched, modified);
        return result;
    }

    private static async Task InsertConditionalAsync<T>(DbContext context, T entity, RevisionUpdate? revision,
        CancellationToken cancellation) where T : IEntityBase
    {
        var originalRevision = revision?.Entity.Revision;
        if (revision != null) revision.Entity.Revision = Guid.NewGuid().ToString("N");
        entity.ModifiedOn = DateTimeOffset.Now;
        try
        {
            await context.Collection<T>().InsertOneAsync(context.Session, entity, cancellationToken: cancellation);
        }
        catch
        {
            if (revision != null) revision.Entity.Revision = originalRevision!;
            entity.ModifiedOn = default;
            throw;
        }
    }

    private static async Task<UpdateResult> UpdateConditionalAsync<T>(DbContext context, T entity, TrackedSaveContext save,
        BsonDiffResult changes, CancellationToken cancellation) where T : IEntityBase
    {
        var revision = save.Revision;
        var nextRevision = revision == null ? null : Guid.NewGuid().ToString("N");
        var modifiedOn = DateTimeOffset.Now;
        var document = entity.ToBsonDocument(save.Type.EntityType);
        var set = new BsonDocument();
        var unset = new BsonDocument();
        foreach (var field in changes.Differences.Keys)
        {
            if (field == revision?.Field) continue;
            if (document.TryGetValue(field, out var value)) set[field] = value;
            else unset[field] = 1;
        }
        if (revision != null) set[revision.Field] = nextRevision;
        var update = Builders<T>.Update.Set(e => e.ModifiedOn, modifiedOn);
        if (set.ElementCount > 0) update = Builders<T>.Update.Combine(update, new BsonDocument("$set", set));
        if (unset.ElementCount > 0) update = Builders<T>.Update.Combine(update, new BsonDocument("$unset", unset));
        var collection = context.Collection<T>();
        UpdateResult result;
        try
        {
            result = await collection.UpdateOneAsync(context.Session, save.FilterFor(entity), update,
                new UpdateOptions { IsUpsert = false }, cancellation);
        }
        catch (MongoException error) when (error is MongoCommandException { Code: 112 }
            or MongoWriteException { WriteError.Code: 112 })
        {
            if (revision != null) throw new RevisionConflictException(save.Type.EntityType, entity.Id, revision.Expected, error);
            throw new OptimisticConcurrencyException(save.Type.EntityType, entity.Id, error);
        }
        if (result.MatchedCount == 0)
        {
            // With several conditions, a matching version identifies a business-condition failure.
            if (revision != null)
            {
                var versionStillMatches = save.HasMultipleFilters && await collection.Find(context.Session,
                    Builders<T>.Filter.Eq(e => e.Id, entity.Id) & revision.Filter).AnyAsync(cancellation);
                if (!versionStillMatches) throw new RevisionConflictException(save.Type.EntityType, entity.Id, revision.Expected);
            }
            throw new OptimisticConcurrencyException(save.Type.EntityType, entity.Id);
        }
        if (revision != null) revision.Entity.Revision = nextRevision!;
        entity.ModifiedOn = modifiedOn;
        return result;
    }
}
