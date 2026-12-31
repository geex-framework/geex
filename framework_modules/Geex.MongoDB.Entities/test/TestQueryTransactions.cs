using System;
using System.Linq;
using System.Threading.Tasks;
using Geex;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Driver;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass]
[DoNotParallelize]
public class TestQueryTransactions
{
    public sealed class TransactionCountRow : EntityBase<TransactionCountRow>
    {
        public string Batch { get; set; } = "";
    }

    private readonly string _batch = Guid.NewGuid().ToString("N");

    [TestCleanup]
    public Task Cleanup() => DB.Collection<TransactionCountRow>().DeleteManyAsync(row => row.Batch == _batch);

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Unfiltered_counts_and_paged_totals_follow_the_transaction(bool commit)
    {
        using var writer = new DbContext();
        writer.Query<TransactionCountRow>().AsNoTracking().Count().ShouldBe(0);
        var first = writer.Attach(new TransactionCountRow { Batch = _batch });
        await writer.SaveChanges();

        var second = new TransactionCountRow { Batch = _batch };
        await using (writer.StartExplicitTransaction())
        {
            writer.IsInExplicitTransaction.ShouldBeTrue();
            writer.Attach(second);
            await writer.SaveChanges();

            using var observer = new DbContext();
            CheckView("observer", observer, first.Id);
            DB.Queryable<TransactionCountRow>().LongCount().ShouldBe(1L);
            CheckView("writer", writer, first.Id, second.Id);
            if (commit) await writer.CommitExplicitTransaction();
        }

        using var reopened = new DbContext();
        CheckView("reopened", reopened, commit ? [first.Id, second.Id] : [first.Id]);
    }

    private static void CheckView(string view, DbContext reader, params string[] expectedIds)
    {
        var rows = reader.Query<TransactionCountRow>().AsNoTracking();
        var page = new Geex.PagedList<TransactionCountRow>(rows,
            new PagedListQueryRequestBase { PageIndex = 2, PageSize = 1 });
        rows.ToList().Select(row => row.Id).Order().ShouldBe(expectedIds.Order(), view);
        page.Items.Count.ShouldBe(expectedIds.Length - 1, view);

        var count = expectedIds.Length;
        (rows.Count(), rows.LongCount(), page.TotalCount, page.TotalPage)
            .ShouldBe((count, (long)count, count, count), $"{view} Count/LongCount/TotalCount/TotalPage");
    }
}
