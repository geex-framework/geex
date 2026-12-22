using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Entities.Exceptions;
using MongoDB.Entities.Interceptors;

namespace MongoDB.Entities;

public static partial class DB
{
    private const string DuplicateFieldKey = "MongoDB.Entities.DuplicateField";

    public static string? GetDuplicateField(this MongoWriteException error) => error.Data[DuplicateFieldKey] as string;

    private const string TrackedEntityTypeKey = "MongoDB.Entities.TrackedEntityType";

    /// <summary>Returns the CLR type of the tracked write without changing the driver's original exception.</summary>
    public static Type? GetTrackedEntityType(this MongoWriteException error) => error.Data[TrackedEntityTypeKey] as Type;

    internal static async Task<IBulkWriteResult> SaveTrackedAsync<T>(IEnumerable<IEntityBase> tracked,
        Dictionary<IEntityBase, TrackedSaveContext> contexts, DbContext context, CancellationToken cancellation,
        bool deferOrdinarySnapshots) where T : IEntityBase
    {
        var collection = context.Collection<T>();
        if (contexts.Count == 0)
            return await SaveBatchAsync(tracked.Cast<T>(), context, cancellation, runInterceptors: false,
                targetCollection: collection, updateSnapshot: !deferOrdinarySnapshots);
        var ordinary = new List<T>();
        var conditional = new List<TrackedSaveContext>();
        foreach (var entity in tracked)
        {
            if (!contexts.TryGetValue(entity, out var write) || !write.RequiresConditionalWrite) ordinary.Add((T)entity);
            else if (write.NeedsWrite) conditional.Add(write);
        }
        var result = await SaveBatchAsync(ordinary, context, cancellation, runInterceptors: false,
            targetCollection: collection, updateSnapshot: !deferOrdinarySnapshots);
        conditional.Sort(static (left, right) => string.CompareOrdinal(left.Entity.Id, right.Entity.Id));
        long inserted = 0, matched = 0, modified = 0;
        foreach (var save in conditional)
        {
            var entity = (T)save.Entity;
            try
            {
                if (save.Changes == null)
                {
                    await InsertConditionalAsync(collection, context, entity, cancellation);
                    inserted++;
                }
                else
                {
                    if (entity is not IRevisioned)
                        await CheckChanges(save.Type.ToTyped<T>(), context, save.Original!, entity, save.Type.MemberMapsWithoutSpecial,
                            save.Changes, collection);
                    var update = await UpdateConditionalAsync(collection, context, save, cancellation);
                    matched += update.MatchedCount;
                    modified += update.ModifiedCount;
                }
            }
            catch (MongoWriteException error)
            {
                // A single-document write loses the generic target type carried by bulk write errors.
                error.Data[TrackedEntityTypeKey] = save.Type.EntityType;
                if (entity is IDuplicateKeyResolver resolver &&
                    error.WriteError is { Category: ServerErrorCategory.DuplicateKey } duplicate &&
                    duplicate.Details?.Contains("keyPattern") != true)
                {
                    try
                    {
                        var field = await resolver.ResolveDuplicateFieldAsync(context, cancellation);
                        if (field != null) error.Data[DuplicateFieldKey] = field;
                    }
                    catch (Exception)
                    {
                        // A best-effort lookup cannot replace the original rejected write.
                    }
                }
                throw;
            }
            context.UpdateDbDataCache(entity);
        }
        result.AddConditionalWrites(inserted, matched, modified);
        return result;
    }

    private static async Task InsertConditionalAsync<T>(IMongoCollection<T> collection, DbContext context, T entity,
        CancellationToken cancellation) where T : IEntityBase
    {
        var revisioned = entity as IRevisioned;
        var originalRevision = revisioned?.Revision;
        if (revisioned != null) revisioned.Revision = Guid.NewGuid().ToString("N");
        entity.ModifiedOn = DateTimeOffset.Now;
        try
        {
            await collection.InsertOneAsync(context.Session, entity, cancellationToken: cancellation);
        }
        catch
        {
            if (revisioned != null) revisioned.Revision = originalRevision!;
            entity.ModifiedOn = default;
            throw;
        }
    }

    private static async Task<UpdateResult> UpdateConditionalAsync<T>(IMongoCollection<T> collection, DbContext context,
        TrackedSaveContext save, CancellationToken cancellation) where T : IEntityBase
    {
        var entity = (T)save.Entity;
        var revisionField = save.Type.RevisionElementName;
        var nextRevision = revisionField == null ? null : Guid.NewGuid().ToString("N");
        var modifiedOn = DateTimeOffset.Now;
        BsonDocument? document = null;
        var set = new BsonDocument();
        var unset = new BsonDocument();
        if (save.Original!.GetType() != save.Type.EntityType) set["_t"] = save.Type.Discriminators;
        foreach (var field in save.Changes!.Differences.Keys)
        {
            if (field == revisionField) continue;
            document ??= entity.ToBsonDocument(save.Type.EntityType);
            if (document.TryGetValue(field, out var value)) set[field] = value;
            else unset[field] = 1;
        }
        if (revisionField != null) set[revisionField] = nextRevision;
        var update = Builders<T>.Update.Set(Cache<T>.ModifiedOnField, modifiedOn);
        if (set.ElementCount > 0) update = Builders<T>.Update.Combine(update, new BsonDocument("$set", set));
        if (unset.ElementCount > 0) update = Builders<T>.Update.Combine(update, new BsonDocument("$unset", unset));
        UpdateResult result;
        try
        {
            result = await collection.UpdateOneAsync(context.Session, save.FilterFor(entity), update,
                new UpdateOptions { IsUpsert = false }, cancellation);
        }
        catch (MongoException error) when (error is MongoCommandException { Code: 112 }
            or MongoWriteException { WriteError.Code: 112 })
        {
            if (revisionField != null) throw new RevisionConflictException(save.Type.EntityType, entity.Id, save.ExpectedRevision, error);
            throw new OptimisticConcurrencyException(save.Type.EntityType, entity.Id, error);
        }
        if (result.MatchedCount == 0)
        {
            // With several conditions, a matching version identifies a business-condition failure.
            if (revisionField != null)
            {
                var versionStillMatches = save.HasMultipleFilters && await collection.Find(context.Session,
                    Builders<T>.Filter.Eq(Cache<T>.IdField, entity.Id) & RevisionSaveInterceptor.Match(revisionField, save.ExpectedRevision)).AnyAsync(cancellation);
                if (!versionStillMatches) throw new RevisionConflictException(save.Type.EntityType, entity.Id, save.ExpectedRevision);
            }
            throw new OptimisticConcurrencyException(save.Type.EntityType, entity.Id);
        }
        if (entity is IRevisioned revisioned) revisioned.Revision = nextRevision!;
        entity.ModifiedOn = modifiedOn;
        return result;
    }
}
