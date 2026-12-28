using System;
using System.Collections.Generic;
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
    public async Task Conditional_inserts_acquire_keys_in_id_order()
    {
        using var context = new DbContext();
        var writes = new List<string>();
        var notes = Enumerable.Range(0, 16).Select(_ => context.Attach(new RevisionedNote())).ToArray();
        foreach (var note in notes)
            note.OnSerializingName = () =>
            {
                if (note.Revision.Length > 0) writes.Add(note.Id);
            };
        await context.SaveChanges();
        writes.Distinct().ShouldBe(notes.Select(x => x.Id).Order(StringComparer.Ordinal));
    }

    [TestMethod]
    public async Task Conditional_writes_check_the_same_root_and_id_first_across_work_units()
    {
        using var writer = new DbContext();
        var other = writer.Attach(new RevisionedNote());
        var notes = Enumerable.Range(0, 8).Select(_ => writer.Attach(new RevisionOnlyNote())).ToArray();
        await writer.SaveChanges();
        using var second = new DbContext();
        second.Query<RevisionedNote>().Single(x => x.Id == other.Id).Name = "stale";
        var ids = notes.Select(x => x.Id).Order(StringComparer.Ordinal).ToArray();
        foreach (var id in ids.Reverse())
            second.Query<RevisionOnlyNote>().Single(x => x.Id == id).Name = "stale";
        other.Name = "winner";
        foreach (var note in notes) note.Name = "winner";
        await writer.SaveChanges();

        var error = await Should.ThrowAsync<RevisionConflictException>(() => second.SaveChanges());
        error.EntityType.ShouldBe(typeof(RevisionOnlyNote));
        error.EntityId.ShouldBe(ids[0]);
    }

    [TestMethod]
    public async Task Tracked_revision_distinguishes_local_changes_from_committed_data_without_save_hooks()
    {
        using var context = new DbContext();
        var note = context.Attach(new RevisionedNote { Name = "before" });
        TrackedRevision<RevisionedNote> State() => context.GetTrackedRevision<RevisionedNote>(note.Id);
        State().HasUncommittedChanges.ShouldBeTrue();
        await context.SaveChanges();
        var revision = note.Revision;
        State().Entity.ShouldBeSameAs(note);
        State().OriginalRevision.ShouldBe(revision);
        State().HasUncommittedChanges.ShouldBeFalse();
        note.Name = "after";
        State().HasUncommittedChanges.ShouldBeTrue();
        note.Name = "before";
        State().HasUncommittedChanges.ShouldBeFalse();
        note.MarkRevisionChanged();
        State().HasUncommittedChanges.ShouldBeTrue();
        note.Saves.ShouldBe(1);
        await context.SaveChanges();
        note.Revision.ShouldNotBe(revision);
        State().HasUncommittedChanges.ShouldBeFalse();
        context.Detach(note);
        State().Entity.ShouldBeNull();
        State().HasUncommittedChanges.ShouldBeFalse();
    }

    [TestMethod]
    public async Task Tracked_revision_of_deleted_entity_remains_pending_until_explicit_commit()
    {
        using var context = new DbContext();
        var note = context.Attach(new RevisionedNote());
        await context.SaveChanges();
        var initial = note.Revision;
        await using var transaction = context.StartExplicitTransaction();
        await note.DeleteAsync();
        await context.SaveChanges();
        var state = context.GetTrackedRevision<RevisionedNote>(note.Id);
        state.Entity.ShouldBeNull();
        state.HasUncommittedChanges.ShouldBeTrue();
        state.OriginalRevision.ShouldBe(initial);
        await context.CommitExplicitTransaction();
        context.GetTrackedRevision<RevisionedNote>(note.Id).HasUncommittedChanges.ShouldBeFalse();
        using var reader = new DbContext();
        reader.Query<RevisionedNote>().Any(x => x.Id == note.Id).ShouldBeFalse();
    }

    [TestMethod]
    public async Task Tracked_revision_preserves_the_first_version_until_explicit_commit()
    {
        using var context = new DbContext();
        var note = context.Attach(new RevisionedNote());
        var other = context.Attach(new RevisionedNote());
        await context.SaveChanges();
        var initial = note.Revision;
        await using var transaction = context.StartExplicitTransaction();
        for (var i = 1; i <= 2; i++)
        {
            note.Value = i;
            await context.SaveChanges();
            var state = context.GetTrackedRevision<RevisionedNote>(note.Id);
            state.HasUncommittedChanges.ShouldBeTrue();
            state.OriginalRevision.ShouldBe(initial);
            context.GetTrackedRevision<RevisionedNote>(other.Id).HasUncommittedChanges.ShouldBeFalse();
        }
        await context.CommitExplicitTransaction();
        var committed = context.GetTrackedRevision<RevisionedNote>(note.Id);
        committed.HasUncommittedChanges.ShouldBeFalse();
        committed.OriginalRevision.ShouldBe(note.Revision);
        committed.OriginalRevision.ShouldNotBe(initial);
    }

    [TestMethod]
    public async Task Tracked_dates_compare_the_persisted_utc_millisecond()
    {
        using var context = new DbContext();
        var note = context.Attach(new RevisionedNote());
        var date = new DateTimeOffset(2026, 5, 1, 12, 0, 0, 123, TimeSpan.Zero);
        note.CreatedOn = date;
        var collection = context.Collection<RevisionedNote>();
        try
        {
            await context.SaveChanges();
            var revision = note.Revision;

            var persisted = (await collection.Find(x => x.Id == note.Id).SingleAsync()).CreatedOn;
            var offset = persisted.Offset == TimeSpan.Zero ? TimeSpan.FromHours(3) : TimeSpan.Zero;
            note.CreatedOn = date.ToOffset(offset).AddTicks(9999);
            (await context.SaveChanges()).ModifiedCount.ShouldBe(0);
            note.Revision.ShouldBe(revision);

            note.CreatedOn = new DateTimeOffset(persisted.DateTime, offset);
            (await context.SaveChanges()).ModifiedCount.ShouldBe(1);
            note.Revision.ShouldNotBe(revision);
            var saved = await collection.Find(x => x.Id == note.Id).SingleAsync();
            saved.CreatedOn.ShouldBe(note.CreatedOn);

            note.CreatedOn = note.CreatedOn.AddMilliseconds(1);
            (await context.SaveChanges()).ModifiedCount.ShouldBe(1);
            (await collection.Find(x => x.Id == note.Id).SingleAsync()).CreatedOn.ShouldBe(note.CreatedOn);
        }
        finally
        {
            await collection.DeleteOneAsync(x => x.Id == note.Id);
        }
    }

    [TestMethod]
    public async Task Marking_only_the_revision_serializes_business_fields_once_for_the_new_snapshot()
    {
        using var context = new DbContext();
        var note = context.Attach(new RevisionedNote { Name = "before" });
        var collection = context.Collection<RevisionedNote>();
        try
        {
            await context.SaveChanges();
            var previous = note.Revision;
            var serializations = 0;
            note.OnSerializingName = () => serializations++;
            note.MarkRevisionChanged();

            (await context.SaveChanges()).ModifiedCount.ShouldBe(1);
            serializations.ShouldBe(1);
            note.Revision.ShouldNotBe(previous);
            var stored = await collection.Find(x => x.Id == note.Id).SingleAsync();
            stored.Name.ShouldBe("before");
            stored.Revision.ShouldBe(note.Revision);
            (await context.SaveChanges()).ModifiedCount.ShouldBe(0);
            serializations.ShouldBe(1);

            previous = note.Revision;
            note.MarkRevisionChanged();
            note.Name = "after";
            (await context.SaveChanges()).ModifiedCount.ShouldBe(1);
            stored = await collection.Find(x => x.Id == note.Id).SingleAsync();
            stored.Name.ShouldBe("after");
            stored.Revision.ShouldBe(note.Revision);
            stored.Revision.ShouldNotBe(previous);
        }
        finally
        {
            await collection.DeleteOneAsync(x => x.Id == note.Id);
        }
    }

    [TestMethod]
    public async Task Changing_the_original_revision_in_a_business_hook_cannot_overwrite_a_newer_version()
    {
        using var owner = new DbContext();
        var winner = owner.Attach(new RevisionedNote { Name = "initial" });
        var collection = owner.Collection<RevisionedNote>();
        try
        {
            await owner.SaveChanges();
            using var editor = new DbContext();
            var stale = editor.Query<RevisionedNote>().Single(x => x.Id == winner.Id);
            var expected = stale.Revision;
            winner.Name = "winner";
            await owner.SaveChanges();
            string? originalRevision = null;
            stale.OnSavingOriginal = original =>
            {
                originalRevision = original.Revision;
                original.Revision = winner.Revision;
            };
            stale.Name = "stale";

            var error = await Should.ThrowAsync<RevisionConflictException>(() => editor.SaveChanges());
            originalRevision.ShouldBe(expected);
            error.ExpectedRevision.ShouldBe(expected);
            var stored = await collection.Find(x => x.Id == winner.Id).SingleAsync();
            stored.Name.ShouldBe("winner");
            stored.Revision.ShouldBe(winner.Revision);
        }
        finally
        {
            await collection.DeleteOneAsync(x => x.Id == winner.Id);
        }
    }

    [TestMethod]
    public async Task Saving_an_entity_with_an_unmapped_revision_fails_before_insert()
    {
        using var context = new DbContext();
        var note = context.Attach(new UnmappedRevisionNote());
        var collection = context.Collection<UnmappedRevisionNote>();
        try
        {
            var error = await Should.ThrowAsync<InvalidOperationException>(() => context.SaveChanges());
            error.Message.ShouldContain(nameof(UnmappedRevisionNote));
            error.Message.ShouldContain(nameof(IRevisioned.Revision));
            (await collection.CountDocumentsAsync(x => x.Id == note.Id)).ShouldBe(0);
        }
        finally
        {
            await collection.DeleteOneAsync(x => x.Id == note.Id);
        }
    }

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
        note.RequiredName = "first";
        context.PreSaveChanges += () => { note.PendingName = "second"; return Task.CompletedTask; };
        var updated = await context.SaveChanges();
        updated.ModifiedCount.ShouldBe(1);
        updated.Results[typeof(RevisionedNote)].MatchedCount.ShouldBe(1);
        note.Revision.ShouldNotBe(first);
        note.Saves.ShouldBe(3);
        note.TrackedSaves.ShouldBe(3);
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
    [DataRow(false)]
    [DataRow(true)]
    public async Task Tracked_delete_compares_the_read_revision_and_aborts_earlier_writes(bool legacy)
    {
        using var stale = new DbContext();
        _ = stale.Collection<NoteBase>();
        NoteBase row = new VersionedNoteSubtype();
        stale.Attach(row);
        await stale.SaveChanges();
        if (legacy)
        {
            await stale.Collection<NoteBase>().UpdateOneAsync(x => x.Id == row.Id, Builders<NoteBase>.Update.Unset("rev"));
            stale.Detach(row);
            row = stale.Query<NoteBase>().Single(x => x.Id == row.Id);
        }
        using var other = new DbContext();
        var newer = other.Query<NoteBase>().Single(x => x.Id == row.Id);
        newer.Name = "submitted";
        await other.SaveChanges();

        await using var transaction = stale.StartExplicitTransaction();
        var prior = stale.Attach(new GuardedNote { Name = "rollback" });
        await stale.SaveChanges();
        ((IRevisioned)row).Revision = ((IRevisioned)newer).Revision;
        var conflict = await Should.ThrowAsync<RevisionConflictException>(() => row.DeleteAsync());
        conflict.EntityId.ShouldBe(row.Id);
        stale.Session.IsInTransaction.ShouldBeFalse();
        (await other.Collection<GuardedNote>().CountDocumentsAsync(x => x.Id == prior.Id)).ShouldBe(0);
        (await other.Collection<NoteBase>().Find(x => x.Id == row.Id).SingleAsync()).Name.ShouldBe("submitted");
    }

    [TestMethod]
    public async Task Mixed_delete_rolls_back_the_ordinary_row_when_a_revision_changes()
    {
        using var context = new DbContext();
        var plain = context.Attach(new NoteBase());
        var guarded = context.Attach(new VersionedNoteSubtype());
        await context.SaveChanges();
        using var other = new DbContext();
        var winner = other.Query<NoteBase>().Single(x => x.Id == guarded.Id);
        winner.Name = "changed";
        await other.SaveChanges();

        await Should.ThrowAsync<RevisionConflictException>(() => context.DeleteAsync<NoteBase>(new NoteBase[] { plain, guarded }));
        (await other.Collection<NoteBase>().CountDocumentsAsync(x => x.Id == plain.Id || x.Id == guarded.Id)).ShouldBe(2);
    }

    [TestMethod]
    public async Task Tracked_delete_without_transaction_support_keeps_the_row()
    {
        using var seed = new DbContext();
        var note = seed.Attach(new RevisionedNote());
        await seed.SaveChanges();
        using var stale = new DbContext { SupportTransaction = false };
        var loaded = stale.Query<RevisionedNote>().Single(x => x.Id == note.Id);
        await Should.ThrowAsync<InvalidOperationException>(() => loaded.DeleteAsync());
        (await seed.Collection<RevisionedNote>().CountDocumentsAsync(x => x.Id == note.Id)).ShouldBe(1);
    }

    [TestMethod]
    public async Task Tracked_delete_accepts_a_matching_alias_and_a_missing_legacy_revision()
    {
        using var seed = new DbContext();
        var current = seed.Attach(new RevisionedNote());
        var legacy = seed.Attach(new RevisionedNote());
        await seed.SaveChanges();
        await seed.Collection<RevisionedNote>().UpdateOneAsync(x => x.Id == legacy.Id, Builders<RevisionedNote>.Update.Unset("rev"));
        using var writer = new DbContext();
        foreach (var id in new[] { current.Id, legacy.Id })
        {
            var loaded = writer.Query<RevisionedNote>().Single(x => x.Id == id);
            (await loaded.DeleteAsync()).ShouldBe(1);
            await writer.SaveChanges();
            (await seed.Collection<RevisionedNote>().CountDocumentsAsync(x => x.Id == id)).ShouldBe(0);
        }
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
        Should.Throw<InvalidOperationException>(() => stale.MarkRevisionChanged());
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
    [DataRow(1, false)]
    [DataRow(4, true)]
    [DataRow(8, false)]
    public async Task Contextual_filters_check_the_stored_fields_and_only_update_the_target(int storedStage, bool matches)
    {
        using var context = new DbContext();
        var note = context.Attach(new GuardedNote { Stage = 4, Name = "original" });
        var other = context.Attach(new GuardedNote { Stage = 4, Name = "other" });
        await context.SaveChanges();
        var collection = context.Collection<GuardedNote>();
        await collection.UpdateOneAsync(x => x.Id == note.Id, Builders<GuardedNote>.Update.Set(x => x.Stage, storedStage));
        note.Configure = save =>
        {
            save.AddUpdateFilter(Builders<GuardedNote>.Filter.Gte(x => x.Stage, 2));
            save.AddUpdateFilter(Builders<GuardedNote>.Filter.Lte(x => x.Stage, 6));
        };
        note.Name = "updated";
        if (matches)
            (await context.SaveChanges()).ModifiedCount.ShouldBe(1);
        else
        {
            var error = await Should.ThrowAsync<OptimisticConcurrencyException>(() => context.SaveChanges());
            error.EntityId.ShouldBe(note.Id);
        }
        var stored = await collection.Find(x => x.Id == note.Id).SingleAsync();
        stored.Name.ShouldBe(matches ? "updated" : "original");
        stored.Stage.ShouldBe(storedStage);
        (await collection.Find(x => x.Id == other.Id).SingleAsync()).Name.ShouldBe("other");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_business_filter_preserves_ordinary_field_conflict_and_merge_rules(bool sameField)
    {
        using var first = new DbContext();
        var current = first.Attach(new GuardedNote { Stage = 4, Name = "original" });
        await first.SaveChanges();
        using var second = new DbContext();
        var other = second.Query<GuardedNote>().Single(x => x.Id == current.Id);
        other.Configure = save => save.AddUpdateFilter(Builders<GuardedNote>.Filter.Eq(x => x.Stage, 5));
        (await second.SaveChanges()).ModifiedCount.ShouldBe(0);
        await first.Collection<GuardedNote>().UpdateOneAsync(x => x.Id == current.Id,
            Builders<GuardedNote>.Update.Set(x => x.Stage, 5).Set(x => x.ModifiedOn, other.ModifiedOn.AddSeconds(1)));
        if (sameField)
        {
            other.Stage = 6;
            var error = await Should.ThrowAsync<OptimisticConcurrencyException>(() => second.SaveChanges());
            error.ConflictingFields.Single().FieldName.ShouldBe("stage");
        }
        else
        {
            other.Name = "merged";
            (await second.SaveChanges()).ModifiedCount.ShouldBe(1);
        }
        var stored = await first.Collection<GuardedNote>().Find(x => x.Id == current.Id).SingleAsync();
        stored.Stage.ShouldBe(5);
        stored.Name.ShouldBe(sameField ? "original" : "merged");
    }

    [TestMethod]
    public async Task A_new_entity_with_an_update_filter_cannot_replace_an_existing_id()
    {
        using var owner = new DbContext();
        var original = owner.Attach(new GuardedNote { Name = "original", Stage = 1 });
        await owner.SaveChanges();
        using var other = new DbContext();
        var candidate = other.Attach(new GuardedNote { Id = original.Id, Name = "replacement" });
        candidate.Configure = save => save.AddUpdateFilter(Builders<GuardedNote>.Filter.Eq(x => x.Stage, 2));
        var error = await Should.ThrowAsync<MongoWriteException>(() => other.SaveChanges());
        error.WriteError.Code.ShouldBe(11000);
        error.GetTrackedEntityType().ShouldBe(typeof(GuardedNote));
        candidate.ModifiedOn.ShouldBe(default);
        (await owner.Collection<GuardedNote>().Find(x => x.Id == original.Id).SingleAsync()).Name.ShouldBe("original");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_business_filter_and_the_revision_filter_both_guard_the_same_update(bool staleRevision)
    {
        using var owner = new DbContext();
        var current = owner.Attach(new RevisionedNote { Name = "original" });
        await owner.SaveChanges();
        using var editor = new DbContext();
        var note = editor.Query<RevisionedNote>().Single(x => x.Id == current.Id);
        var expected = note.Revision;
        if (staleRevision)
        {
            current.Value = 5;
            await owner.SaveChanges();
        }
        note.RequiredName = staleRevision ? "original" : "unmatched";
        note.PendingName = "business edit";
        if (staleRevision)
            (await Should.ThrowAsync<RevisionConflictException>(() => editor.SaveChanges())).ExpectedRevision.ShouldBe(expected);
        else
            (await Should.ThrowAsync<OptimisticConcurrencyException>(() => editor.SaveChanges())).EntityId.ShouldBe(note.Id);
        note.Saves.ShouldBe(1);
        note.TrackedSaves.ShouldBe(1);
        note.Revision.ShouldBe(expected);
        var stored = await owner.Collection<RevisionedNote>().Find(x => x.Id == current.Id).SingleAsync();
        stored.Name.ShouldBe("original");
        stored.Value.ShouldBe(current.Value);
        stored.Revision.ShouldBe(current.Revision);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Partial_saves_apply_only_the_original_business_hook(bool batch, bool exclude)
    {
        using var context = new DbContext();
        var note = context.Attach(new RevisionedNote { Name = "original", Value = 3 });
        await context.SaveChanges();
        var revision = note.Revision;
        note.RequiredName = "unmatched";
        note.PendingName = "partial edit";
        note.Value = 9;
        if (batch && exclude) await context.SaveExceptAsync<RevisionedNote>([note], x => new { x.Value });
        else if (batch) await context.SaveOnlyAsync<RevisionedNote>([note], x => new { x.Name });
        else if (exclude) await context.SaveExceptAsync(note, x => new { x.Value });
        else await context.SaveOnlyAsync(note, x => new { x.Name });

        note.Saves.ShouldBe(2);
        note.TrackedSaves.ShouldBe(1);
        var stored = await context.Collection<RevisionedNote>().Find(x => x.Id == note.Id).SingleAsync();
        stored.Name.ShouldBe("partial edit");
        stored.Value.ShouldBe(3);
        stored.Revision.ShouldBe(revision);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Direct_saves_still_use_only_the_original_business_hook(bool batch)
    {
        using var context = new DbContext();
        var note = context.Attach(new RevisionedNote { Name = "original" });
        await context.SaveChanges();
        var revision = note.Revision;
        note.PendingName = "direct edit";
        note.RequiredName = "unmatched";
        if (batch) await DB.SaveAsync<RevisionedNote>([note], context);
        else await DB.SaveAsync(note, context);
        note.Saves.ShouldBe(2);
        note.TrackedSaves.ShouldBe(1);
        var stored = await context.Collection<RevisionedNote>().Find(x => x.Id == note.Id).SingleAsync();
        stored.Name.ShouldBe("direct edit");
        stored.Revision.ShouldBe(revision);
    }

    [TestMethod]
    public async Task Inserting_an_existing_id_preserves_the_original_document_and_driver_error()
    {
        using var first = new DbContext();
        var original = first.Attach(new RevisionedNote { Name = "original" });
        await first.SaveChanges();
        using var second = new DbContext();
        var duplicate = second.Attach(new RevisionedNote { Id = original.Id, Name = "duplicate" });
        var error = await Should.ThrowAsync<MongoWriteException>(() => second.SaveChanges());
        error.WriteError.Code.ShouldBe(11000);
        error.GetTrackedEntityType().ShouldBe(typeof(RevisionedNote));
        duplicate.Revision.ShouldBe("");
        duplicate.ModifiedOn.ShouldBe(default);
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
    [BsonIgnore] public int TrackedSaves { get; private set; }
    [BsonIgnore] public string? RequiredName { get; set; }
    [BsonIgnore] public Action? OnSerializingName { get; set; }
    [BsonIgnore] public Action<IRevisioned>? OnSavingOriginal { get; set; }

    public bool ShouldSerializeName()
    {
        OnSerializingName?.Invoke();
        return true;
    }

    public Task InterceptOnSave(IEntityBase originalValue)
    {
        Saves++;
        if (originalValue is IRevisioned original) OnSavingOriginal?.Invoke(original);
        if (PendingName != null) Name = PendingName;
        return Task.CompletedTask;
    }

    public Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
    {
        TrackedSaves++;
        if (RequiredName != null) context.AddUpdateFilter(Builders<RevisionedNote>.Filter.Eq(x => x.Name, RequiredName));
        return Task.CompletedTask;
    }
}

public class UnmappedRevisionNote : EntityBase<UnmappedRevisionNote>, IRevisioned
{
    [BsonIgnore] public string Revision { get; set; } = "";
}

public class GuardedNote : EntityBase<GuardedNote>, ISaveIntercepted
{
    [BsonElement("stage")] public int Stage { get; set; }
    public string Name { get; set; } = "";
    [BsonIgnore] public Action<TrackedSaveContext>? Configure { get; set; }

    public Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
    {
        Configure?.Invoke(context);
        return Task.CompletedTask;
    }
}
