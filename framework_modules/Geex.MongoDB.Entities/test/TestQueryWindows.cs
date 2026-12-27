using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.Entities.Utilities;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass]
public class TestQueryWindows
{
    private readonly string _batch = Guid.NewGuid().ToString("N");

    [TestInitialize]
    public async Task Seed()
    {
        using var writer = new DbContext();
        string?[] keys = ["Z", "a", null, "中文", "\uE000", "\U00010000"];
        for (var i = 0; i < keys.Length; i++)
            writer.Attach(new WindowRow { Batch = _batch, Key = keys[i], Rank = i });
        await writer.SaveChanges();
    }

    [TestCleanup]
    public Task Cleanup() => DB.Collection<WindowRow>().DeleteManyAsync(row => row.Batch == _batch);

    private IQueryable<WindowRow> Rows(DbContext context) => context.Query<WindowRow>().Where(row => row.Batch == _batch);

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Nested_saves_publish_the_reordered_pages_only_on_outer_commit(bool commit)
    {
        int[] original = [0, 1, 2, 3, 4, 5];
        int[] reordered = [-2, -1, 0, 1, 3, 4];

        void CheckPages(DbContext reader, int[] ranks)
        {
            var ordered = Rows(reader).OrderBy(row => row.Rank);
            ordered.Count().ShouldBe(ranks.Length);
            ordered.Skip(2).Take(3).Select(row => row.Rank).ToList().ShouldBe(ranks.Skip(2).Take(3));
            ordered.Select(row => row.Rank).ToList().ShouldBe(ranks);
        }

        using (var writer = new DbContext())
        await using (writer.StartExplicitTransaction())
        {
            Rows(writer).Single(row => row.Rank == 5).Rank = -1;
            await writer.SaveChanges();
            await using (writer.StartExplicitTransaction())
            {
                await Rows(writer).Single(row => row.Rank == 2).DeleteAsync();
                await writer.SaveChanges();
            }

            writer.Attach(new WindowRow { Batch = _batch, Rank = -2 });
            await writer.SaveChanges();
            CheckPages(writer, reordered);
            using var observer = new DbContext();
            CheckPages(observer, original);
            if (commit) await writer.CommitExplicitTransaction();
        }

        using var reopened = new DbContext();
        CheckPages(reopened, commit ? reordered : original);
    }

    [TestMethod]
    public void Unchanged_rows_keep_database_order_and_identity_across_pages()
    {
        using var context = new DbContext();
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var query = Rows(context).Where(row => row.Rank < 2).OrderBy(row => row.Key).ThenBy(row => row.Id);
            var first = query.Take(1).ToList().Single();
            first.Key.ShouldBe("Z");
            first.TransientNote = "local";
            query.Skip(1).Take(1).ToList().Single().Key.ShouldBe("a");
            query.First().ShouldBeSameAs(first);
            first.TransientNote.ShouldBe("local");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [TestMethod]
    public void Pending_edits_and_inserts_keep_binary_order_for_primary_and_secondary_keys()
    {
        using var context = new DbContext();
        var query = Rows(context);
        var edited = query.Single(row => row.Rank == 1);
        edited.Key = "a2";
        var added = context.Attach(new WindowRow { Batch = _batch, Rank = 1, Key = "B" });
        var ordered = query.OrderBy(row => row.Key).ThenBy(row => row.Id);
        string?[] keys = [null, "B", "Z", "a2", "中文", "\uE000", "\U00010000"];
        ordered.ToList().Select(row => row.Key).ShouldBe(keys);
        ordered.Skip(1).First().ShouldBeSameAs(added);
        ordered.Skip(3).First().ShouldBeSameAs(edited);
        query.OrderBy(row => row.Batch).ThenByDescending(row => row.Key).ToList()
            .Select(row => row.Key).ShouldBe(keys.Reverse());
        query.AsNoTracking().OrderBy(row => row.Key).ToList()
            .Select(row => row.Key).ShouldBe(new string?[] { null, "Z", "a", "中文", "\uE000", "\U00010000" });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Explicit_scalar_defaults_keep_matching_zero_and_enforce_single_cardinality(bool noTracking)
    {
        using var context = new DbContext();
        var rows = Rows(context);
        if (noTracking) rows = rows.AsNoTracking();
        var ranks = rows.OrderBy(row => row.Rank).Select(row => row.Rank);
        ranks.FirstOrDefault(-1).ShouldBe(0);
        ranks.Where(rank => rank < 0).SingleOrDefault(-1).ShouldBe(-1);
        ranks.FirstOrDefault(rank => rank < 0, -1).ShouldBe(-1);
        ranks.SingleOrDefault(rank => rank < 0, -1).ShouldBe(-1);
        ranks.SingleOrDefault(rank => rank == 0, -1).ShouldBe(0);
        ranks.Skip(2).FirstOrDefault(rank => rank > 2, -1).ShouldBe(3);
        Should.Throw<InvalidOperationException>(() => ranks.SingleOrDefault(-1));
        Should.Throw<InvalidOperationException>(() => ranks.SingleOrDefault(rank => rank < 2, -1));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Explicit_default_entity_is_returned_without_attaching_it(bool noTracking)
    {
        using var context = new DbContext();
        var rows = Rows(context);
        if (noTracking) rows = rows.AsNoTracking();
        var fallback = new WindowRow();
        rows.FirstOrDefault(row => row.Rank < 0, fallback).ShouldBeSameAs(fallback);
        rows.Where(row => row.Rank < 0).SingleOrDefault(fallback).ShouldBeSameAs(fallback);
        ((IEntityBase)fallback).DbContext.ShouldBeNull();
        context.MemoryDataCache[typeof(WindowRow)].ShouldBeEmpty();
        var match = rows.SingleOrDefault(row => row.Rank == 1, fallback);
        match.Key.ShouldBe("a");
        if (noTracking) context.MemoryDataCache[typeof(WindowRow)].ShouldBeEmpty();
        else rows.FirstOrDefault(row => row.Rank == 1, fallback).ShouldBeSameAs(match);
    }
}

public class WindowRow : EntityBase<WindowRow>
{
    public string Batch { get; set; } = "";
    public int Rank { get; set; }
    public string? Key { get; set; }
    [BsonIgnore] public string? TransientNote { get; set; }
}
