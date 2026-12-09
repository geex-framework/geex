using System.Linq;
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
public class TestTrackedEntityConversion
{
    [TestMethod]
    [DataRow("missing")]
    [DataRow("scalar")]
    [DataRow("array")]
    public async Task A_stored_base_can_become_revisioned_and_only_one_writer_can_claim_it(string discriminator)
    {
        using var seed = new DbContext();
        var original = seed.Attach(new NoteBase { Name = "before" });
        await seed.SaveChanges();
        var raw = seed.DefaultDb.GetCollection<BsonDocument>(seed.Collection<NoteBase>().CollectionNamespace.CollectionName);
        var id = new BsonDocument("_id", ObjectId.Parse(original.Id));
        var update = Builders<BsonDocument>.Update;
        await raw.UpdateOneAsync(id, discriminator switch
        {
            "missing" => update.Unset("_t"),
            "scalar" => update.Set("_t", nameof(NoteBase)),
            _ => update.Set("_t", new BsonArray { nameof(NoteBase) })
        });

        using var first = new DbContext();
        using var second = new DbContext();
        var winner = first.Query<NoteBase>().Single(x => x.Id == original.Id).CastEntity<VersionedNoteSubtype>();
        var stale = second.Query<NoteBase>().Single(x => x.Id == original.Id).CastEntity<VersionedNoteSubtype>();
        winner.Label = "claimed";
        (await first.SaveChanges()).ModifiedCount.ShouldBe(1);
        winner.Revision.ShouldNotBeNullOrEmpty();
        await Should.ThrowAsync<RevisionConflictException>(() => second.SaveChanges());
        var stored = await raw.Find(id).SingleAsync();
        stored["_t"].AsBsonArray.Last().AsString.ShouldBe(nameof(VersionedNoteSubtype));
        stored["rev"].AsString.ShouldBe(winner.Revision);
        stored["optional_label"].AsString.ShouldBe("claimed");
        (await seed.Collection<NoteBase>().Find(x => x.Id == original.Id).SingleAsync())
            .ShouldBeOfType<VersionedNoteSubtype>();
    }

    [TestMethod]
    public async Task Conversion_compares_the_persisted_revision_even_after_local_edits()
    {
        using var context = new DbContext();
        var original = context.Attach(new RevisionedConversionRoot { Name = "before" });
        await context.SaveChanges();
        var expected = original.Revision;
        original.Revision = "local edit";
        original.Name = "after";
        var child = original.CastEntity<RevisionedConversionChild>();
        (await context.SaveChanges()).ModifiedCount.ShouldBe(1);
        var stored = (await context.Collection<RevisionedConversionRoot>().Find(x => x.Id == child.Id).SingleAsync())
            .ShouldBeOfType<RevisionedConversionChild>();
        stored.Name.ShouldBe("after");
        stored.Revision.ShouldBe(child.Revision);
        stored.Revision.ShouldNotBe(expected);
        stored.Revision.ShouldNotBe("local edit");
    }

    [TestMethod]
    public async Task A_conditioned_conversion_cannot_replace_a_competing_subtype()
    {
        using var first = new DbContext();
        var original = first.Attach(new ConditionalConversionRoot { Name = "open" });
        await first.SaveChanges();
        using var second = new DbContext();
        var competing = second.Query<ConditionalConversionRoot>().Single(x => x.Id == original.Id);
        var winner = original.CastEntity<ReviewedConversion>();
        competing.CastEntity<ClosedConversion>();
        (await first.SaveChanges()).ModifiedCount.ShouldBe(1);
        var conflict = await Should.ThrowAsync<OptimisticConcurrencyException>(() => second.SaveChanges());
        conflict.EntityId.ShouldBe(winner.Id);
        (await first.Collection<ConditionalConversionRoot>().Find(x => x.Id == winner.Id).SingleAsync())
            .ShouldBeOfType<ReviewedConversion>();
    }
}

[BsonDiscriminator(RootClass = true)]
[BsonKnownTypes(typeof(RevisionedConversionChild))]
public class RevisionedConversionRoot : EntityBase<RevisionedConversionRoot>, IRevisioned
{
    public string Name { get; set; } = "";
    [BsonElement("rev")] public string Revision { get; set; } = "";
}

public class RevisionedConversionChild : RevisionedConversionRoot { }

[BsonDiscriminator(RootClass = true)]
[BsonKnownTypes(typeof(ReviewedConversion), typeof(ClosedConversion))]
public class ConditionalConversionRoot : EntityBase<ConditionalConversionRoot>, ISaveIntercepted
{
    public string Name { get; set; } = "";

    public Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
    {
        if (originalValue != null)
            context.AddUpdateFilter(Builders<ConditionalConversionRoot>.Filter.Eq(x => x.Name, "open"));
        return Task.CompletedTask;
    }
}

public class ReviewedConversion : ConditionalConversionRoot { }
public class ClosedConversion : ConditionalConversionRoot { }
