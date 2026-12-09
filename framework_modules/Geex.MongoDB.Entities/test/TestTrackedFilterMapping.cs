using System;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.Entities.Exceptions;
using MongoDB.Entities.Interceptors;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass]
public class TestTrackedFilterMapping
{
    [TestMethod]
    [DataRow(4, 9, true, false)]
    [DataRow(9, 4, false, false)]
    [DataRow(4, 9, true, true)]
    [DataRow(9, 4, false, true)]
    public async Task Mapped_class_and_raw_BSON_filters_match_the_stored_alias(int stage, int decoy, bool allowed, bool raw)
    {
        using var context = new DbContext();
        var note = context.Attach(new MappedFilterNote { Stage = stage, Decoy = decoy, Name = "before" });
        var collection = context.Collection<MappedFilterNote>();
        try
        {
            await context.SaveChanges();
            note.Configure = save =>
            {
                if (raw) save.AddUpdateFilter<IMappedStage>(new BsonDocument("stored_stage", 4));
                else save.AddUpdateFilter(Builders<MappedFilterNote>.Filter.Eq(x => x.Stage, 4));
            };
            note.Name = "after";
            if (allowed) await context.SaveChanges();
            else await Should.ThrowAsync<OptimisticConcurrencyException>(() => context.SaveChanges());
            (await collection.Find(x => x.Id == note.Id).SingleAsync()).Name.ShouldBe(allowed ? "after" : "before");
        }
        finally
        {
            await collection.DeleteOneAsync(x => x.Id == note.Id);
        }
    }

    [TestMethod]
    public async Task Interface_member_filter_is_rejected_before_the_entity_is_written()
    {
        using var context = new DbContext();
        var note = context.Attach(new MappedFilterNote { Stage = 4, Decoy = 9, Name = "before" });
        var collection = context.Collection<MappedFilterNote>();
        try
        {
            await context.SaveChanges();
            note.Configure = save => save.AddUpdateFilter(Builders<IMappedStage>.Filter.Eq(x => x.Stage, 4));
            note.Name = "must not be saved";
            var error = await Should.ThrowAsync<ArgumentException>(() => context.SaveChanges());
            error.Message.ShouldContain(nameof(MappedFilterNote));
            (await collection.Find(x => x.Id == note.Id).SingleAsync()).Name.ShouldBe("before");
        }
        finally
        {
            await collection.DeleteOneAsync(x => x.Id == note.Id);
        }
    }
}

public interface IMappedStage : IEntityBase { int Stage { get; } }

public class MappedFilterNote : EntityBase<MappedFilterNote>, IMappedStage, ISaveIntercepted
{
    [BsonElement("stored_stage")] public int Stage { get; set; }
    [BsonElement("Stage")] public int Decoy { get; set; }
    public string Name { get; set; } = "";
    [BsonIgnore] public Action<TrackedSaveContext>? Configure { get; set; }

    public Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
    {
        Configure?.Invoke(context);
        return Task.CompletedTask;
    }
}
