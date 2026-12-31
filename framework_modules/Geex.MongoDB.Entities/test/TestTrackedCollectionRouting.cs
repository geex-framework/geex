using System;
using System.Linq;
using System.Threading.Tasks;
using Geex.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass]
public class TestTrackedCollectionRouting
{
    private sealed class RoutedContext : DbContext
    {
        internal IMongoDatabase Destination { get; } =
            DB.DefaultDb.Client.GetDatabase($"tracked-routing-{ObjectId.GenerateNewId()}");

        public override IMongoCollection<T> Collection<T>()
            => Destination.GetCollection<T>(DB.Collection<T>().CollectionNamespace.CollectionName);
    }

    private sealed class RoutedWork(IServiceProvider services, RoutedContext route) : GeexDbContext(services)
    {
        public override IMongoCollection<T> Collection<T>() => route.Collection<T>();
    }

    [TestMethod]
    public async Task Routed_queries_and_ID_deletion_find_the_saved_record()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var writer = new RoutedContext();
        var note = writer.Attach(new GuardedNote { Name = "routed" });
        try
        {
            await writer.SaveChanges();
            writer.Query<GuardedNote>().Single(x => x.Id == note.Id).ShouldBeSameAs(note);
            using var work = new RoutedWork(services, writer);
            work.Query<GuardedNote>().AsNoTracking().Single(x => x.Id == note.Id).Name.ShouldBe("routed");
            (await work.DeleteAsync<GuardedNote>(note.Id)).ShouldBe(1);
            await work.SaveChanges();
            (await writer.Collection<GuardedNote>().CountDocumentsAsync(x => x.Id == note.Id)).ShouldBe(0);
        }
        finally
        {
            await writer.Destination.Client.DropDatabaseAsync(writer.Destination.DatabaseNamespace.DatabaseName);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Predicate_deletion_selects_and_removes_only_routed_matches(bool viaUnitOfWork)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var context = new RoutedContext();
        var selected = context.Collection<GuardedNote>();
        var global = DB.Collection<GuardedNote>();
        var keep = context.Attach(new GuardedNote { Name = "keep" });
        context.Attach(new GuardedNote { Name = "remove" });
        try
        {
            await context.SaveChanges();
            var duplicate = await selected.Find(x => x.Id == keep.Id).SingleAsync();
            duplicate.Name = "remove";
            await global.InsertOneAsync(duplicate);
            using var work = new RoutedWork(services, context);
            var count = viaUnitOfWork
                ? await work.DeleteAsync<GuardedNote>(x => x.Name == "remove")
                : await DB.DeleteAsync<GuardedNote>(x => x.Name == "remove", context);
            await work.SaveChanges();
            count.ShouldBe(1);
            (await selected.Find(FilterDefinition<GuardedNote>.Empty).SingleAsync()).Id.ShouldBe(keep.Id);
            (await global.Find(x => x.Id == keep.Id).SingleAsync()).Name.ShouldBe("remove");
        }
        finally
        {
            await global.DeleteOneAsync(x => x.Id == keep.Id);
            await context.Destination.Client.DropDatabaseAsync(context.Destination.DatabaseNamespace.DatabaseName);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Tracked_batch_and_conditional_writes_use_the_context_collection(bool withConditions)
    {
        using var context = new RoutedContext();
        var ordinary = context.Attach(new GuardedNote { Name = "ordinary" });
        var other = context.Attach(new GuardedNote { Name = "other", Stage = 4 });
        RevisionOnlyNote? revisioned = null;
        if (withConditions)
        {
            other.Configure = save => save.AddUpdateFilter(Builders<GuardedNote>.Filter.Eq(x => x.Stage, 4));
            revisioned = context.Attach(new RevisionOnlyNote { Name = "version one" });
        }

        var selected = context.Collection<GuardedNote>();
        var global = DB.Collection<GuardedNote>();
        var ids = Builders<GuardedNote>.Filter.In(x => x.Id, [ordinary.Id, other.Id]);
        try
        {
            await context.SaveChanges();
            (await selected.CountDocumentsAsync(ids)).ShouldBe(2);
            (await global.CountDocumentsAsync(ids)).ShouldBe(0);
            var revision = revisioned?.Revision;
            if (revisioned != null) revisioned.Name = "version two";
            ordinary.Name = "ordinary edit";
            other.Name = "other edit";
            await context.SaveChanges();
            (await selected.Find(x => x.Id == ordinary.Id).SingleAsync()).Name.ShouldBe("ordinary edit");
            (await selected.Find(x => x.Id == other.Id).SingleAsync()).Name.ShouldBe("other edit");
            (await global.CountDocumentsAsync(ids)).ShouldBe(0);
            if (revisioned != null)
            {
                var saved = await context.Collection<RevisionOnlyNote>().Find(x => x.Id == revisioned.Id).SingleAsync();
                saved.Name.ShouldBe("version two");
                saved.Revision.ShouldNotBe(revision);
                (await DB.Collection<RevisionOnlyNote>().CountDocumentsAsync(x => x.Id == revisioned.Id)).ShouldBe(0);
            }
        }
        finally
        {
            await global.DeleteManyAsync(ids);
            if (revisioned != null) await DB.Collection<RevisionOnlyNote>().DeleteOneAsync(x => x.Id == revisioned.Id);
            await context.Destination.Client.DropDatabaseAsync(context.Destination.DatabaseNamespace.DatabaseName);
        }
    }

    [TestMethod]
    public async Task Tracked_delete_targets_the_same_collection_as_the_tracked_save()
    {
        using var context = new RoutedContext();
        var selected = context.Collection<GuardedNote>();
        var global = DB.Collection<GuardedNote>();
        var tracked = context.Attach(new GuardedNote { Name = "selected" });
        await context.SaveChanges();
        var id = tracked.Id;
        try
        {
            await global.InsertOneAsync(new GuardedNote { Id = id, Name = "default" });
            (await tracked.DeleteAsync()).ShouldBe(1);
            await context.SaveChanges();
            (await selected.CountDocumentsAsync(x => x.Id == id)).ShouldBe(0);
            (await global.Find(x => x.Id == id).SingleAsync()).Name.ShouldBe("default");
        }
        finally
        {
            await global.DeleteOneAsync(x => x.Id == id);
            await context.Destination.Client.DropDatabaseAsync(context.Destination.DatabaseNamespace.DatabaseName);
        }
    }

    [TestMethod]
    public async Task Detached_ordinary_update_without_a_snapshot_targets_the_context_collection()
    {
        using var context = new RoutedContext();
        var selected = context.Collection<GuardedNote>();
        var global = DB.Collection<GuardedNote>();
        var id = ObjectId.GenerateNewId().ToString();
        try
        {
            await selected.InsertOneAsync(new GuardedNote { Id = id, Name = "selected", ModifiedOn = DateTimeOffset.UtcNow });
            await global.InsertOneAsync(new GuardedNote { Id = id, Name = "default" });
            var note = context.Attach(await selected.Find(x => x.Id == id).SingleAsync());
            note.Name = "updated";
            await context.SaveChanges();
            (await selected.Find(x => x.Id == id).SingleAsync()).Name.ShouldBe("updated");
            (await global.Find(x => x.Id == id).SingleAsync()).Name.ShouldBe("default");
        }
        finally
        {
            await global.DeleteOneAsync(x => x.Id == id);
            await context.Destination.Client.DropDatabaseAsync(context.Destination.DatabaseNamespace.DatabaseName);
        }
    }
}
