using System;
using System.Collections.Generic;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.Entities.Core.Comparers;

namespace MongoDB.Entities.Interceptors;

public sealed class TrackedSaveContext
{
    private readonly List<BsonDocument> _filters = [];

    internal TrackedSaveContext(IEntityBase entity, IEntityBase? original)
    {
        Entity = entity;
        Original = original;
        Type = DB.GetCacheInfo(entity.GetType());
    }

    public IEntityBase Entity { get; }
    internal IEntityBase? Original { get; }
    internal CacheInfo Type { get; }
    internal RevisionUpdate? Revision { get; set; }
    internal BsonDiffResult? Changes { get; private set; }
    internal bool HasFilters => _filters.Count != 0;
    internal bool HasMultipleFilters => _filters.Count > 1;

    internal void PrepareWrite(bool inTransaction)
    {
        if (Original == null && Entity.ModifiedOn != default)
            throw new InvalidOperationException($"Load {Type.EntityType.Name} [{Entity.Id}] in this unit of work before editing it.");
        Changes = Original == null ? null : BsonDataDiffer.DiffEntity(Type, Original, Entity, BsonDiffMode.Full, Type.MemberMapsWithoutSpecial);
        if (Revision != null && Changes?.AreEqual != true && !inTransaction)
            throw new InvalidOperationException("Saving changes to revisioned entities requires a MongoDB transaction.");
    }

    /// <summary>Requires this condition in addition to the entity ID and all other update filters.</summary>
    public void AddUpdateFilter<T>(FilterDefinition<T> filter) where T : IEntityBase
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (Entity is not T) throw new ArgumentException($"The update filter must apply to {Type.EntityType.Name}.", nameof(filter));
        var registry = BsonSerializer.SerializerRegistry;
        _filters.Add(filter.Render(registry.GetSerializer<T>(), registry).DeepClone().AsBsonDocument);
    }

    internal FilterDefinition<T> FilterFor<T>(T entity) where T : IEntityBase
    {
        var filter = Builders<T>.Filter.Eq(x => x.Id, entity.Id);
        foreach (var condition in _filters)
            filter &= condition;
        return filter;
    }
}
