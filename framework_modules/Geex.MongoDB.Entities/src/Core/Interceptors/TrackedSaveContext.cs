using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.Entities.Core.Comparers;

namespace MongoDB.Entities.Interceptors;

public sealed class TrackedSaveContext
{
    private List<BsonDocument>? _filters;

    internal TrackedSaveContext(IEntityBase entity, IEntityBase? original)
    {
        Entity = entity;
        Original = original;
        ExpectedRevision = (original as IRevisioned)?.Revision;
        Type = DB.GetCacheInfo(entity.GetType());
        if (entity is IRevisioned && Type.RevisionElementName == null)
            throw new InvalidOperationException($"{Type.EntityType.Name} must map its Revision property to a BSON string field.");
    }

    public IEntityBase Entity { get; }
    /// <summary>Called at most once with the final entities that registered this resolver. The first non-null result replaces the driver error.</summary>
    public Func<IEnumerable<IEntityBase>, MongoException, CancellationToken, Task<Exception?>>? ResolveWriteError { internal get; set; }

    internal IEntityBase? Original { get; }
    internal CacheInfo Type { get; }
    internal string? ExpectedRevision { get; }
    internal BsonDiffResult? Changes { get; private set; }
    internal bool NeedsWrite { get; private set; }
    internal bool RequiresConditionalWrite => Entity is IRevisioned || _filters is { Count: > 0 };
    internal bool HasMultipleFilters => _filters is { Count: > 1 };

    internal BsonDiffResult? CompareSnapshot(BsonDiffMode mode) => Original == null ? null
        : BsonDataDiffer.DiffEntity(Type, Original, Entity, mode, Type.MemberMapsWithoutSpecial);

    internal void PrepareWrite(bool revisionChanged)
    {
        if (Original == null && Entity.ModifiedOn != default)
            throw new InvalidOperationException($"Load {Type.EntityType.Name} [{Entity.Id}] in this unit of work before editing it.");
        Changes = CompareSnapshot(BsonDiffMode.Full);
        if (Original != null && Original.GetType() != Type.EntityType)
            RequireOriginalDiscriminator(DB.GetCacheInfo(Original.GetType()));
        NeedsWrite = revisionChanged || Changes?.AreEqual != true;
    }

    private void RequireOriginalDiscriminator(CacheInfo source)
    {
        // Query equality to a scalar also matches descendant arrays containing that ancestor.
        var hierarchy = source.Discriminators.IsBsonArray ? source.Discriminators : new BsonArray { source.Discriminators };
        var accepted = new BsonArray { source.ClassMap.Discriminator, hierarchy };
        if (source.EntityType == source.RootEntityType) accepted.Add(BsonNull.Value);
        var stored = new BsonDocument("$ifNull", new BsonArray { "$_t", BsonNull.Value });
        var matches = new BsonDocument("$in", new BsonArray { stored, new BsonDocument("$literal", accepted) });
        AddUpdateFilter<IEntityBase>(new BsonDocument("$expr", matches));
    }

    /// <summary>Requires this condition in addition to the entity ID and all other update filters.</summary>
    public void AddUpdateFilter<T>(FilterDefinition<T> filter) where T : IEntityBase
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (Entity is not T) throw new ArgumentException($"The update filter must apply to {Type.EntityType.Name}.", nameof(filter));
        if (typeof(T).IsInterface && filter is not BsonDocumentFilterDefinition<T>)
            throw new ArgumentException($"Use the mapped entity class {Type.EntityType.Name} for typed filters, or supply a BSON document with stored field names.", nameof(filter));
        var registry = BsonSerializer.SerializerRegistry;
        var document = filter is BsonDocumentFilterDefinition<T> bson ? bson.Document : filter.Render(registry.GetSerializer<T>(), registry);
        (_filters ??= []).Add(document.DeepClone().AsBsonDocument);
    }

    internal FilterDefinition<T> FilterFor<T>(T entity) where T : IEntityBase
    {
        var filter = Builders<T>.Filter.Eq(Cache<T>.IdField, entity.Id);
        if (_filters == null) return filter;
        foreach (var condition in _filters)
            filter &= condition;
        return filter;
    }
}
