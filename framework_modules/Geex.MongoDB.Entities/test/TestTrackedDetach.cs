using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.Entities.Interceptors;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass]
public class TestTrackedDetach
{
    [TestMethod]
    public void Marking_a_revision_requires_the_current_tracked_instance()
    {
        using var context = new DbContext();
        IRevisioned note = new RevisionOnlyNote();
        Should.Throw<InvalidOperationException>(() => note.MarkRevisionChanged());

        context.Attach(note);
        var untracked = context.AttachNoTracking(new RevisionOnlyNote { Id = note.Id });
        Should.Throw<InvalidOperationException>(() => untracked.MarkRevisionChanged());

        context.Detach(typeof(RevisionOnlyNote), [note.Id]);
        var current = context.Attach(new RevisionOnlyNote { Id = note.Id });
        Should.Throw<InvalidOperationException>(() => note.MarkRevisionChanged());
        current.MarkRevisionChanged();
    }

    [TestMethod]
    public async Task Batch_detach_clears_revision_marks_only_for_the_detached_instances()
    {
        using var context = new DbContext();
        var first = context.Attach(new RevisionOnlyNote());
        var second = context.Attach(new RevisionedNote { Id = first.Id });
        var kept = context.Attach(new RevisionOnlyNote());
        await context.SaveChanges();
        var firstRevision = first.Revision;
        var secondRevision = second.Revision;
        var keptRevision = kept.Revision;
        first.MarkRevisionChanged();
        second.MarkRevisionChanged();
        kept.MarkRevisionChanged();

        context.Detach<IEntityBase>([first, second]);
        context.MemoryDataCache[typeof(RevisionOnlyNote)].ContainsKey(first.Id).ShouldBeFalse();
        context.MemoryDataCache[typeof(RevisionedNote)].ContainsKey(second.Id).ShouldBeFalse();
        context.Attach(first);
        context.Attach(second);
        context.UpdateDbDataCache(await context.Collection<RevisionOnlyNote>().Find(x => x.Id == first.Id).SingleAsync());
        context.UpdateDbDataCache(await context.Collection<RevisionedNote>().Find(x => x.Id == second.Id).SingleAsync());

        (await context.SaveChanges()).ModifiedCount.ShouldBe(1);
        first.Revision.ShouldBe(firstRevision);
        second.Revision.ShouldBe(secondRevision);
        kept.Revision.ShouldNotBe(keptRevision);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_hook_can_remove_or_replace_another_pending_entity(bool replace)
    {
        using var context = new DbContext();
        var first = context.Attach(new DetachingNote { Name = "first" });
        var second = context.Attach(new DetachingNote { Name = "second" });
        var legacy = new List<DetachingNote>();
        var contextual = new List<DetachingNote>();
        DetachingNote? removed = null;
        DetachingNote? replacement = null;
        void Configure(DetachingNote entity, DetachingNote peer)
        {
            entity.OnSaving = () =>
            {
                legacy.Add(entity);
                if (removed != null) return;
                removed = peer;
                context.Detach(peer);
                if (!replace) return;
                var next = context.Attach(new DetachingNote { Id = peer.Id, Name = "replacement" });
                replacement = next;
                next.OnSaving = () => legacy.Add(next);
                next.OnTrackedSaving = () => contextual.Add(next);
            };
            entity.OnTrackedSaving = () => contextual.Add(entity);
        }
        Configure(first, second);
        Configure(second, first);
        await context.SaveChanges();

        removed.ShouldNotBeNull();
        legacy.ShouldNotContain(removed);
        contextual.ShouldNotContain(removed);
        legacy.Count.ShouldBe(replace ? 2 : 1);
        contextual.Count.ShouldBe(legacy.Count);
        var stored = await context.Collection<DetachingNote>().Find(x => x.Id == removed.Id).FirstOrDefaultAsync();
        if (replace)
        {
            legacy.ShouldContain(replacement!);
            contextual.ShouldContain(replacement!);
            stored.Name.ShouldBe("replacement");
        }
        else stored.ShouldBeNull();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Only_the_final_instances_can_resolve_a_failed_save(bool replace)
    {
        using var seed = new DbContext();
        var original = seed.Attach(new RevisionedNote { Name = "original" });
        await seed.SaveChanges();

        using var work = new DbContext();
        work.Attach(new RevisionedNote { Id = original.Id, Name = "duplicate" });
        var note = work.Attach(new GuardedNote());
        var calls = new List<IEntityBase>();
        void Observe(TrackedSaveContext save) => save.ResolveWriteError = (entities, _, _) =>
        {
            calls.AddRange(entities);
            return Task.FromResult<Exception?>(null);
        };
        note.Configure = save =>
        {
            Observe(save);
            work.Detach(note);
            if (replace) work.Attach(new GuardedNote { Id = note.Id, Configure = Observe });
        };

        var error = await Should.ThrowAsync<MongoWriteException>(() => work.SaveChanges());
        error.WriteError.Code.ShouldBe(11000);
        calls.Count.ShouldBe(replace ? 1 : 0);
        if (replace) calls[0].ShouldNotBeSameAs(note);
        (await seed.Collection<RevisionedNote>().Find(x => x.Id == original.Id).SingleAsync()).Name.ShouldBe("original");
    }

    [TestMethod]
    public async Task Detaching_in_the_legacy_hook_skips_the_tracked_hook_on_the_same_instance()
    {
        using var context = new DbContext();
        var note = context.Attach(new DetachingNote());
        var trackedCalls = 0;
        note.OnSaving = () => context.Detach(note);
        note.OnTrackedSaving = () => trackedCalls++;
        await context.SaveChanges();
        trackedCalls.ShouldBe(0);
        (await context.Collection<DetachingNote>().CountDocumentsAsync(x => x.Id == note.Id)).ShouldBe(0);
    }
}

public class DetachingNote : EntityBase<DetachingNote>, ISaveIntercepted
{
    public string Name { get; set; } = "";
    [BsonIgnore] public Action? OnSaving { get; set; }
    [BsonIgnore] public Action? OnTrackedSaving { get; set; }

    public Task InterceptOnSave(IEntityBase originalValue)
    {
        OnSaving?.Invoke();
        return Task.CompletedTask;
    }

    public Task InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
    {
        OnTrackedSaving?.Invoke();
        return Task.CompletedTask;
    }
}
