using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Driver;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass]
public class TestTrackedSaveRetry
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Starting_a_transaction_before_reading_preserves_the_commit_owner(bool explicitOwner)
    {
        using var seed = new DbContext();
        var book = seed.Attach(new Book { Title = "Original" });
        try
        {
            await seed.SaveChanges();
            using var work = new DbContext();
            await using var transaction = explicitOwner ? work.StartExplicitTransaction() : null;
            work.TryEnsureTransaction().ShouldBeTrue();
            work.Session.IsInTransaction.ShouldBeTrue();
            work.Query<Book>().Single(x => x.Id == book.Id).Title = "Updated";
            var committed = 0;
            work.AfterSave(book.Id, () => { committed++; return Task.CompletedTask; });
            work.TryEnsureTransaction().ShouldBeTrue();
            await work.SaveChanges();
            if (explicitOwner)
            {
                committed.ShouldBe(0);
                (await DB.Collection<Book>().Find(x => x.Id == book.Id).SingleAsync()).Title.ShouldBe("Original");
                await work.CommitExplicitTransaction();
            }
            committed.ShouldBe(1);
            (await DB.Collection<Book>().Find(x => x.Id == book.Id).SingleAsync()).Title.ShouldBe("Updated");
        }
        finally
        {
            await DB.Collection<Book>().DeleteOneAsync(x => x.Id == book.Id);
        }
    }

    [TestMethod]
    public void A_deployment_without_transactions_leaves_the_decision_to_the_caller()
    {
        using var work = new DbContext { SupportTransaction = false };
        work.TryEnsureTransaction().ShouldBeFalse();
        work.Session.IsInTransaction.ShouldBeFalse();
    }

    [TestMethod]
    [DataRow("dispose")]
    [DataRow("abort")]
    [DataRow("save")]
    [DataRow("explicit-rollback")]
    [DataRow("explicit-commit")]
    public async Task Staged_resources_follow_the_outer_commit_or_abandonment_once(string outcome)
    {
        var result = new List<string>();
        using (var context = new DbContext())
        {
            context.EnlistResource("one",
                async () => { await Task.Yield(); result.Add("committed"); },
                async () => { await Task.Yield(); result.Add("abandoned"); });
            if (outcome == "abort") await context.AbortTransactionAsync();
            if (outcome == "save")
            {
                await context.SaveChanges();
                await context.SaveChanges();
            }
            if (outcome.StartsWith("explicit-"))
            {
                await using var tx = context.StartExplicitTransaction();
                await context.SaveChanges();
                result.ShouldBeEmpty();
                if (outcome == "explicit-commit") await context.CommitExplicitTransaction();
            }
        }
        result.ShouldBe(new[] { outcome is "save" or "explicit-commit" ? "committed" : "abandoned" });
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task Ordinary_writes_retry_in_a_fresh_transaction_without_replaying_pre_save(int failures)
    {
        using var context = new TransientWriteContext(failures);
        var author = context.Attach(new Author { Name = "retry author" });
        var book = context.Attach(new Book { Title = "retry book" });
        var prepares = 0;
        var aborted = 0;
        context.TransactionAborted += () => aborted++;
        var releases = new List<bool>();
        context.EnlistResource("retry", () => { releases.Add(true); return Task.CompletedTask; },
            () => { releases.Add(false); return Task.CompletedTask; });
        var committedCallbacks = 0;
        var sawSnapshots = false;
        var sawCommittedRows = false;
        context.PreSaveChanges += () => { prepares++; return Task.CompletedTask; };
        context.BeforeInjectedFailure = () =>
        {
            committedCallbacks.ShouldBe(0);
            context.DbDataCache[typeof(Author)].ContainsKey(author.Id).ShouldBeFalse();
            context.DbDataCache[typeof(Book)].ContainsKey(book.Id).ShouldBeFalse();
        };
        context.AfterCommit(book.Id, async () =>
        {
            committedCallbacks++;
            sawSnapshots = context.DbDataCache[typeof(Author)].TryGetValue(author.Id, out var first)
                && first is Author cachedAuthor && cachedAuthor.Name == author.Name
                && context.DbDataCache[typeof(Book)].TryGetValue(book.Id, out var second)
                && second is Book cachedBook && cachedBook.Title == book.Title;
            sawCommittedRows = await DB.Collection<Author>().Find(x => x.Id == author.Id).AnyAsync()
                && await DB.Collection<Book>().Find(x => x.Id == book.Id).AnyAsync();
        });
        try
        {
            var result = await context.SaveChanges();
            prepares.ShouldBe(1);
            committedCallbacks.ShouldBe(1);
            releases.ShouldBe(new[] { true });
            sawSnapshots.ShouldBeTrue();
            sawCommittedRows.ShouldBeTrue();
            context.FailuresInjected.ShouldBe(failures);
            aborted.ShouldBe(0);
            context.Transactions.Distinct().Count().ShouldBe(failures + 1);
            result.InsertedCount.ShouldBe(2);
            result.ModifiedCount.ShouldBe(0);
            context.Session.IsInTransaction.ShouldBeFalse();
            (await DB.Collection<Author>().Find(x => x.Id == author.Id).SingleAsync()).Name.ShouldBe(author.Name);
            (await DB.Collection<Book>().Find(x => x.Id == book.Id).SingleAsync()).Title.ShouldBe(book.Title);

            var unchanged = await context.SaveChanges();
            unchanged.InsertedCount.ShouldBe(0);
            unchanged.MatchedCount.ShouldBe(0);
            unchanged.ModifiedCount.ShouldBe(0);
            committedCallbacks.ShouldBe(1);
        }
        finally
        {
            await DB.Collection<Author>().DeleteOneAsync(x => x.Id == author.Id);
            await DB.Collection<Book>().DeleteOneAsync(x => x.Id == book.Id);
        }
    }

    [TestMethod]
    [DataRow("explicit", 1)]
    [DataRow("entity callback", 1)]
    [DataRow("revision", 1)]
    [DataRow("retry limit", 3)]
    public async Task A_terminal_transient_failure_rolls_back_all_roots_and_invalidates_the_context(string boundary, int attempts)
    {
        using var context = new TransientWriteContext(4);
        var author = context.Attach(new Author { Name = "rollback author" });
        var book = context.Attach(new Book { Title = "rollback book" });
        var callbackCount = 0;
        var committedCallbacks = 0;
        context.AfterCommit(book.Id, () => { committedCallbacks++; return Task.CompletedTask; });
        var aborted = 0;
        context.TransactionAborted += () => aborted++;
        var intercepted = boundary == "entity callback"
            ? context.Attach(new NoteBase { OnSaving = () => callbackCount++ }) : null;
        var revisioned = boundary == "revision" ? context.Attach(new RevisionOnlyNote()) : null;
        await using var transaction = boundary == "explicit" ? context.StartExplicitTransaction() : null;

        var error = await Should.ThrowAsync<MongoException>(() => context.SaveChanges());
        error.HasErrorLabel("TransientTransactionError").ShouldBeTrue();
        context.Transactions.Distinct().Count().ShouldBe(attempts);
        context.FailuresInjected.ShouldBe(attempts);
        callbackCount.ShouldBe(boundary == "entity callback" ? 1 : 0);
        aborted.ShouldBe(1);
        context.Session.IsInTransaction.ShouldBeFalse();
        committedCallbacks.ShouldBe(0);
        Should.Throw<InvalidOperationException>(() => context.TryEnsureTransaction());
        await Should.ThrowAsync<InvalidOperationException>(() => context.SaveChanges());
        (await DB.Collection<Author>().Find(x => x.Id == author.Id).AnyAsync()).ShouldBeFalse();
        (await DB.Collection<Book>().Find(x => x.Id == book.Id).AnyAsync()).ShouldBeFalse();
        if (intercepted != null)
            (await DB.Collection<NoteBase>().Find(x => x.Id == intercepted.Id).AnyAsync()).ShouldBeFalse();
        if (revisioned != null)
            (await DB.Collection<RevisionOnlyNote>().Find(x => x.Id == revisioned.Id).AnyAsync()).ShouldBeFalse();
    }

    private sealed class TransientWriteContext(int failuresToInject) : DbContext
    {
        private Type? _firstRoot;
        private Action? _verifyFirstWrite;
        internal List<long> Transactions { get; } = [];
        internal int FailuresInjected { get; private set; }
        internal Action? BeforeInjectedFailure { get; set; }

        public override IMongoCollection<T> Collection<T>()
        {
            var collection = base.Collection<T>();
            if (!Session.IsInTransaction) return collection;
            var transaction = Session.WrappedCoreSession.CurrentTransaction.TransactionNumber;
            if (Transactions.Count == 0 || Transactions[^1] != transaction)
            {
                Transactions.Add(transaction);
                _firstRoot = typeof(T);
                var id = MemoryDataCache[typeof(T)].Values.Single().Id;
                _verifyFirstWrite = () => collection.Find(Session, x => x.Id == id).Any().ShouldBeTrue();
            }
            else if (typeof(T) != _firstRoot && FailuresInjected < failuresToInject)
            {
                // Verify the first root's real write before failing the next root, regardless of dictionary order.
                _verifyFirstWrite!();
                BeforeInjectedFailure?.Invoke();
                FailuresInjected++;
                var error = new MongoException("Transient failure while acquiring the second collection.");
                error.AddErrorLabel("TransientTransactionError");
                throw error;
            }
            return collection;
        }
    }
}
