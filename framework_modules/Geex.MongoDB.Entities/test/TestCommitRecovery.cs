using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Driver;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass, DoNotParallelize]
public class TestCommitRecovery
{
    private static async Task<(IMongoDatabase Admin, string App)> DedicatedReplicaSet()
    {
        var client = DB.DefaultDb.Client;
        var app = client.Settings.ApplicationName;
        if (app?.StartsWith("geex-orm-", StringComparison.Ordinal) != true)
            Assert.Inconclusive("Run scripts/testing/test-server.ps1 -Suite Orm for a dedicated replica set.");

        // Fail points are server-wide. Match the identity obtained inside the disposable container.
        DB.DefaultDb.DatabaseNamespace.DatabaseName.ShouldBe("geex_orm_test");
        client.Settings.Servers.Single().Host.ShouldBe("127.0.0.1");
        var admin = client.GetDatabase("admin");
        var hello = await admin.RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1));
        app.ShouldBe("geex-orm-" + hello["topologyVersion"]["processId"].AsObjectId);
        return (admin, app);
    }

    [TestMethod]
    public async Task Standalone_tracked_delete_recovers_the_commit_without_repeating_the_delete()
    {
        var (admin, app) = await DedicatedReplicaSet();
        using var work = new DbContext();
        var note = work.Attach(new RevisionedNote());
        try
        {
            await work.SaveChanges();
            await WithUncertainCommitReceipts(admin, app, async () =>
            {
                (await note.DeleteAsync()).ShouldBe(1);
            });
            work.Session.IsInTransaction.ShouldBeFalse();
            (await DB.Collection<RevisionedNote>().CountDocumentsAsync(x => x.Id == note.Id)).ShouldBe(0);
        }
        finally
        {
            await DB.Collection<RevisionedNote>().DeleteOneAsync(x => x.Id == note.Id);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_publication_is_visible_and_announced_once_when_commit_receipts_are_uncertain(bool explicitCommit)
    {
        var (admin, app) = await DedicatedReplicaSet();

        using var work = new DbContext();
        await using var transaction = explicitCommit ? work.StartExplicitTransaction() : null;
        var author = work.Attach(new Author { Name = "River Press" });
        var book = work.Attach(new Book { Title = $"Autumn {Guid.NewGuid():N}", GoodAuthorIds = [author.Id] });
        var announcements = new List<(string title, string author)>();
        work.AfterSave(book.Id, async () =>
        {
            var publication = await DB.Collection<Book>().Find(x => x.Id == book.Id).SingleAsync();
            var id = publication.GoodAuthorIds.Single();
            var writer = await DB.Collection<Author>().Find(x => x.Id == id).SingleAsync();
            announcements.Add((publication.Title, writer.Name));
        });

        try
        {
            await WithUncertainCommitReceipts(admin, app, async () =>
            {
                await work.SaveChanges();
                if (explicitCommit)
                {
                    announcements.ShouldBeEmpty();
                    await work.CommitExplicitTransaction();
                }
            });

            announcements.ShouldBe(new[] { (book.Title, author.Name) });
            await work.SaveChanges();
            var published = await DB.Collection<Book>().Find(x => x.Title == book.Title).SingleAsync();
            published.Id.ShouldBe(book.Id);
            announcements.ShouldBe(new[] { (book.Title, author.Name) });
        }
        finally
        {
            await DB.Collection<Book>().DeleteOneAsync(x => x.Id == book.Id);
            await DB.Collection<Author>().DeleteOneAsync(x => x.Id == author.Id);
        }
    }

    private static async Task WithUncertainCommitReceipts(IMongoDatabase admin, string app, Func<Task> operation)
    {
        // A write concern error accompanies a real commit. Cover the driver's own retry as well.
        var started = await admin.RunCommandAsync<BsonDocument>(new BsonDocument
        {
            { "configureFailPoint", "failCommand" },
            { "mode", new BsonDocument("times", 2) },
            { "data", new BsonDocument
                {
                    { "appName", app },
                    { "failCommands", new BsonArray { "commitTransaction" } },
                    { "writeConcernError", new BsonDocument { { "code", 64 }, { "errmsg", "Uncertain publication receipt" } } },
                    { "errorLabels", new BsonArray { "UnknownTransactionCommitResult" } }
                }
            }
        });
        BsonDocument stopped;
        try
        {
            await operation();
        }
        finally
        {
            stopped = await admin.RunCommandAsync<BsonDocument>(new BsonDocument
            {
                { "configureFailPoint", "failCommand" }, { "mode", "off" }
            });
        }
        (stopped["count"].ToInt64() - started["count"].ToInt64()).ShouldBe(2);
    }
}
