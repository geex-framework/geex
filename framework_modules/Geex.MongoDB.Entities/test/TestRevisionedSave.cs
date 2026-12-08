using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.Entities.Exceptions;
using MongoDB.Entities.Interceptors;
using MongoDB.Entities.Tests.Models;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass]
public class TestRevisionedSave
{
    [TestMethod]
    public async Task Save_tracks_new_versions_and_runs_existing_hooks_once_per_save()
    {
        using var context = new DbContext();
        await using var transaction = context.StartExplicitTransaction();
        var note = context.Attach(new RevisionedNote { Name = "first" });
        (await context.SaveChanges()).InsertedCount.ShouldBe(1);
        var first = note.Revision;
        first.ShouldNotBeNullOrEmpty();

        (await context.SaveChanges()).ModifiedCount.ShouldBe(0);
        note.Revision.ShouldBe(first);
        context.PreSaveChanges += () => { note.PendingName = "second"; return Task.CompletedTask; };
        var updated = await context.SaveChanges();
        updated.ModifiedCount.ShouldBe(1);
        updated.Results[typeof(RevisionedNote)].MatchedCount.ShouldBe(1);
        note.Revision.ShouldNotBe(first);
        note.Saves.ShouldBe(3);
        (await context.Collection<RevisionedNote>().Find(x => x.Id == note.Id).FirstOrDefaultAsync()).ShouldBeNull();
        await context.CommitExplicitTransaction();

        var stored = await context.Collection<RevisionedNote>().Find(x => x.Id == note.Id).SingleAsync();
        stored.Name.ShouldBe("second");
        stored.Revision.ShouldBe(note.Revision);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("empty")]
    [DataRow("null")]
    public async Task Only_one_writer_can_claim_a_legacy_revision_even_for_disjoint_edits(string legacy)
    {
        using var first = new DbContext();
        var inserted = first.Attach(new RevisionedNote { Name = "initial", Value = 7 });
        await first.SaveChanges();
        first.Detach(inserted);
        var raw = first.DefaultDb.GetCollection<BsonDocument>(DB.Collection<RevisionedNote>().CollectionNamespace.CollectionName);
        var id = new BsonDocument("_id", ObjectId.Parse(inserted.Id));
        var change = Builders<BsonDocument>.Update;
        var legacyRevision = legacy == "missing" ? change.Unset("rev") : change.Set("rev", legacy == "empty" ? (BsonValue)"" : BsonNull.Value);
        await raw.UpdateOneAsync(id, legacyRevision);

        using var second = new DbContext();
        var winner = first.Query<RevisionedNote>().Single(x => x.Id == inserted.Id);
        var stale = second.Query<RevisionedNote>().Single(x => x.Id == inserted.Id);
        (await second.SaveChanges()).ModifiedCount.ShouldBe(0);
        winner.Name = "winner";
        await first.SaveChanges();
        stale.Value = 9;
        second.Query<RevisionedNote>().Single(x => x.Id == inserted.Id).ShouldBeSameAs(stale);
        var error = await Should.ThrowAsync<RevisionConflictException>(() => second.SaveChanges());
        error.EntityId.ShouldBe(stale.Id);
        error.ExpectedRevision.ShouldBe(stale.Revision);
        error.InnerException.ShouldBeNull();
        var saved = await raw.Find(id).SingleAsync();
        saved["rev"].AsString.ShouldBe(winner.Revision);
        saved["Name"].AsString.ShouldBe("winner");
        saved["Value"].AsInt32.ShouldBe(7);
    }

    [TestMethod]
    public async Task Deleting_a_tracked_document_prevents_resurrection_and_rolls_back_prior_writes()
    {
        using var context = new DbContext();
        var stale = context.Attach(new RevisionedNote());
        await context.SaveChanges();
        await using var transaction = context.StartExplicitTransaction();
        var other = context.Attach(new RevisionedNote { Name = "must roll back" });
        await context.SaveChanges();
        await context.Collection<RevisionedNote>().DeleteOneAsync(x => x.Id == stale.Id);
        stale.Value++;
        var error = await Should.ThrowAsync<RevisionConflictException>(() => context.SaveChanges());
        error.EntityId.ShouldBe(stale.Id);
        context.Session.IsInTransaction.ShouldBeFalse();
        (await context.Collection<RevisionedNote>().CountDocumentsAsync(x => x.Id == stale.Id || x.Id == other.Id)).ShouldBe(0);
        await Should.ThrowAsync<InvalidOperationException>(() => context.SaveChanges());
    }

    [TestMethod]
    public async Task Derived_versioned_entities_share_a_collection_with_ordinary_entities()
    {
        using var context = new DbContext();
        var plain = context.Attach(new NoteBase { Name = "plain" });
        var guarded = context.Attach(new VersionedNoteSubtype { Name = "guarded", Label = "old" });
        (await context.SaveChanges()).InsertedCount.ShouldBe(2);
        var old = guarded.Revision;

        plain.Name = "updated";
        plain.OnSaving = () => guarded.Label = null;
        var result = await context.SaveChanges();
        result.Results[typeof(NoteBase)].ModifiedCount.ShouldBe(2);
        var collection = context.DefaultDb.GetCollection<BsonDocument>(context.Collection<NoteBase>().CollectionNamespace.CollectionName);
        var saved = await collection.Find(new BsonDocument("_id", ObjectId.Parse(guarded.Id))).SingleAsync();
        saved.Contains("optional_label").ShouldBeFalse();
        saved["rev"].AsString.ShouldBe(guarded.Revision);
        guarded.Revision.ShouldNotBe(old);
        var ordinary = await collection.Find(new BsonDocument("_id", ObjectId.Parse(plain.Id))).SingleAsync();
        ordinary["Name"].AsString.ShouldBe("updated");
        ordinary.Contains("rev").ShouldBeFalse();
    }

    [TestMethod]
    public async Task Without_transactions_reading_is_allowed_and_a_revision_write_fails_before_other_tracked_writes()
    {
        using var seed = new DbContext();
        var note = seed.Attach(new RevisionedNote());
        await seed.SaveChanges();

        using var context = new DbContext { SupportTransaction = false };
        var tracked = context.Query<RevisionedNote>().Single(x => x.Id == note.Id);
        var other = context.Attach(new TestEntity { Name = "initial" });
        (await context.SaveChanges()).InsertedCount.ShouldBe(1);
        tracked.Revision.ShouldBe(note.Revision);
        other.Name = "must not persist";
        tracked.PendingName = "requires a transaction";
        await Should.ThrowAsync<InvalidOperationException>(() => context.SaveChanges());
        (await seed.Collection<TestEntity>().Find(x => x.Id == other.Id).SingleAsync()).Name.ShouldBe("initial");
        (await seed.Collection<RevisionedNote>().Find(x => x.Id == note.Id).SingleAsync()).Revision.ShouldBe(note.Revision);
    }

    [TestMethod]
    public async Task Inserting_an_existing_id_preserves_the_original_document_and_driver_error()
    {
        using var first = new DbContext();
        var original = first.Attach(new RevisionedNote { Name = "original" });
        await first.SaveChanges();
        using var second = new DbContext();
        second.Attach(new RevisionedNote { Id = original.Id, Name = "duplicate" });
        var error = await Should.ThrowAsync<MongoWriteException>(() => second.SaveChanges());
        error.WriteError.Code.ShouldBe(11000);
        var stored = await first.Collection<RevisionedNote>().Find(x => x.Id == original.Id).SingleAsync();
        stored.Name.ShouldBe(original.Name);
        stored.Revision.ShouldBe(original.Revision);
    }
}

[BsonDiscriminator(RootClass = true)]
[BsonKnownTypes(typeof(VersionedNoteSubtype))]
public class NoteBase : EntityBase<NoteBase>, ISaveIntercepted
{
    public string Name { get; set; } = "";
    [BsonIgnore] public Action? OnSaving { get; set; }

    public Task InterceptOnSave(IEntityBase originalValue)
    {
        OnSaving?.Invoke();
        return Task.CompletedTask;
    }
}

public class VersionedNoteSubtype : NoteBase, IRevisioned
{
    [BsonElement("rev")] public string Revision { get; set; } = "";
    [BsonElement("optional_label"), BsonIgnoreIfNull] public string? Label { get; set; }
}

public class RevisionedNote : EntityBase<RevisionedNote>, IRevisioned, ISaveIntercepted
{
    [BsonElement("rev")] public string Revision { get; set; } = "";
    public string Name { get; set; } = "";
    public int Value { get; set; }
    [BsonIgnore] public string? PendingName { get; set; }
    [BsonIgnore] public int Saves { get; private set; }

    public Task InterceptOnSave(IEntityBase originalValue)
    {
        Saves++;
        if (PendingName != null) Name = PendingName;
        return Task.CompletedTask;
    }
}
