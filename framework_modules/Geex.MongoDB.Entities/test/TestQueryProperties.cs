using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;

using Geex;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.Entities.InnerQuery;
using MongoDB.Entities.Utilities;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass]
[DoNotParallelize]
public class TestQueryProperties
{
    public interface IInventory : IEntityBase
    {
        int Stock { get; }
        int Remaining { get; }
        bool Ready { get; }
        string Alias { get; }
    }

    public sealed class Inventory : EntityBase<Inventory>, IInventory
    {
        [BsonElement("stored_code")]
        public string Code { get; set; } = "";
        public int Stock { get; set; }
        public int Reserved { get; set; }
        public bool Paused { get; set; }
        public bool? Disabled { get; set; }
        public bool? Enabled => !Disabled;
        public int? Limit { get; set; }
        public const int DefaultLimit = 3;
        public int EffectiveLimit => (Limit ?? DefaultLimit);
        public int Adjustment => -Reserved;
        public string Alias => Code;
        public int Remaining => Stock - Reserved;
        public bool Ready => Remaining > 0 && !Paused;
        public bool HasCapacity => Reserved != 0 && Stock / Reserved >= 1;
        public bool CanAllocate => Reserved == 0 || Stock / Reserved >= 1;
        public int Orderable { get { return Ready ? Remaining : 0; } }
        public int Stored => Stock + 10;
        public int Available => Stored - Reserved;
        public int Unsupported => ReadStock();
        public string LocalCode => Code.Split('.')[0];
        private int ReadStock() => throw new InvalidOperationException("Do not evaluate in memory.");
        public int CycleA => CycleB;
        public int CycleB => CycleA;
    }

    [TestMethod]
    public void CapturedCollectionRunsItsOwnGettersBeforeTranslation()
    {
        using var db = new DbContext();
        var selected = new[] { new Inventory { Code = "a.child" }, new Inventory { Code = "c" } };
        db.Query<Inventory>().AsNoTracking()
            .Where(row => selected.Select(item => item.LocalCode).Contains(row.Code))
            .OrderBy(row => row.Code).Select(row => row.Code).ToList().ShouldBe(["a", "c"]);
    }

    [TestInitialize]
    public async Task Seed()
    {
        if (!BsonClassMap.IsClassMapRegistered(typeof(Inventory)))
            BsonClassMap.RegisterClassMap<Inventory>(map =>
            {
                map.AutoMap();
                map.MapProperty(x => x.Stored).SetElementName("saved_value");
            });
        DB.InterfaceCache[typeof(IInventory)] = BsonClassMap.LookupClassMap(typeof(Inventory));
        var collection = DB.Collection<Inventory>();
        await collection.DeleteManyAsync(x => true);
        await collection.InsertManyAsync([
            new Inventory { Code = "a", Stock = 5, Reserved = 3 },
            new Inventory { Code = "b", Stock = 2, Reserved = 2, Limit = 1 },
            new Inventory { Code = "c", Stock = 8, Reserved = 6 },
            new Inventory { Code = "d", Stock = 9, Paused = true }
        ]);
    }

    [TestMethod]
    public async Task NullableNegationPreservesExplicitNullAndMissingValues()
    {
        var inventory = DB.Collection<Inventory>();
        var update = Builders<Inventory>.Update;
        await inventory.UpdateOneAsync(x => x.Code == "a", update.Set(x => x.Disabled, true));
        await inventory.UpdateOneAsync(x => x.Code == "b", update.Set(x => x.Disabled, false));
        await inventory.UpdateOneAsync(x => x.Code == "c", update.Set(x => x.Disabled, null));
        await inventory.UpdateOneAsync(x => x.Code == "d", update.Unset(x => x.Disabled));

        using var db = new DbContext();
        var rows = db.Query<Inventory>().AsNoTracking();
        rows.OrderBy(x => x.Code).Select(x => x.Enabled).ToList().ShouldBe([false, true, null, null]);
        rows.Count(x => x.Enabled == null).ShouldBe(2);
        rows.Where(x => x.Enabled == true).Select(x => x.Code).ToList().ShouldBe(["b"]);
    }

    [TestMethod]
    public async Task StringLengthUsesUtf16CodeUnitsInProjectionFilterAndPagedSort()
    {
        var inventory = DB.Collection<Inventory>();
        var update = Builders<Inventory>.Update;
        await inventory.UpdateOneAsync(x => x.Code == "a", update.Set(x => x.Code, "😀😀"));
        await inventory.UpdateOneAsync(x => x.Code == "b", update.Set(x => x.Code, "abc"));
        await inventory.UpdateOneAsync(x => x.Code == "c", update.Set(x => x.Code, "汉字"));
        using var db = new DbContext();
        var rows = db.Query<IInventory>().AsNoTracking();
        rows.OrderByDescending(x => x.Alias.Length).Take(2).Select(x => x.Alias).ToList()
            .ShouldBe(["😀😀", "abc"]);
        rows.Where(x => x.Alias.Length == 4).Select(x => x.Alias).ToList().ShouldBe(["😀😀"]);
        rows.OrderBy(x => x.Alias.Length).Select(x => x.Alias.Length).ToList().ShouldBe([1, 2, 3, 4]);
    }

    [TestMethod]
    public void ExpandsNestedPropertiesForFilteringCountingAndProjection()
    {
        using var db = new DbContext();
        var rows = db.Query<Inventory>().AsNoTracking();
        rows.Count(x => x.Ready).ShouldBe(2);
        rows.Any(x => x.Orderable > 2).ShouldBeFalse();
        rows.Where(x => !x.Ready).OrderBy(x => x.Alias).Select(x => x.Alias).ToList().ShouldBe(["b", "d"]);
        var result = rows.Where(x => x.Alias == "a")
            .Select(x => new { x.Ready, x.Remaining, x.Orderable }).Single();
        result.Ready.ShouldBeTrue();
        result.Remaining.ShouldBe(2);
        result.Orderable.ShouldBe(2);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SelectorAggregatesMatchProjectedValues(bool noTracking)
    {
        using var db = new DbContext();
        var rows = db.Query<IInventory>();
        var query = noTracking ? rows.AsNoTracking() : rows;
        var projected = query.Select(x => x.Remaining);
        projected.Min().ShouldBe(0);
        projected.Max().ShouldBe(9);
        query.Min(x => x.Remaining).ShouldBe(projected.Min());
        query.Max(x => x.Remaining).ShouldBe(projected.Max());
        query.Min(x => x.Stock).ShouldBe(2);
        query.Max(x => x.Stock).ShouldBe(9);
        query.Sum(x => x.Remaining).ShouldBe(13);
        query.Average(x => x.Remaining).ShouldBe(3.25);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EmptyAggregatesPreserveNullableAndZeroResults(bool noTracking)
    {
        using var db = new DbContext();
        var rows = db.Query<Inventory>();
        if (noTracking) rows = rows.AsNoTracking();
        var zero = rows.Where(x => x.Code == "b");
        zero.Min(x => x.Remaining).ShouldBe(0);
        zero.Max(x => x.Remaining).ShouldBe(0);
        zero.Average(x => x.Remaining).ShouldBe(0);

        var allNull = rows.Where(x => x.Code == "a");
        allNull.Min(x => x.Limit).ShouldBeNull();
        allNull.Max(x => x.Limit).ShouldBeNull();
        allNull.Average(x => x.Limit).ShouldBeNull();
        allNull.Sum(x => x.Limit).ShouldBe(0);

        foreach (var empty in new[] { rows.Where(x => x.Stock < 0), rows.Take(0) })
        {
            empty.Count().ShouldBe(0);
            empty.Any().ShouldBeFalse();
            empty.Sum(x => x.Remaining).ShouldBe(0);
            empty.Min(x => x.Limit).ShouldBeNull();
            empty.Min(x => (int?)x.Remaining).ShouldBeNull();
            empty.Max(x => x.Alias).ShouldBeNull();
            empty.Average(x => x.Limit).ShouldBeNull();
            empty.Sum(x => x.Limit).ShouldBe(0);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EmptyNonNullableAggregatesRequireAnElement(bool noTracking)
    {
        using var db = new DbContext();
        var rows = db.Query<Inventory>();
        if (noTracking) rows = rows.AsNoTracking();
        foreach (var empty in new[] { rows.Where(x => x.Stock < 0), rows.Take(0) })
        {
            Should.Throw<InvalidOperationException>(() => empty.Min(x => x.Remaining));
            Should.Throw<InvalidOperationException>(() => empty.Max(x => x.Remaining));
            Should.Throw<InvalidOperationException>(() => empty.Average(x => x.Remaining));
        }
    }

    [TestMethod]
    public void StandardizationVisitsTheSourceOnceThroughPagingAndProjection()
    {
        var rows = new[] { 1, 2, 3 }.AsQueryable();
        var query = rows.Where(x => x > 0).OrderBy(x => x).Skip(1).Take(2).Select(x => x + 1);
        var visitor = new SourceCounter(rows.Expression);

        visitor.Visit(query.Expression).ShouldBeSameAs(query.Expression);
        visitor.Visits.ShouldBe(1);
    }

    private sealed class SourceCounter(Expression source) : StandardizeQueryExpressionVisitor
    {
        public int Visits { get; private set; }

        protected override Expression VisitConstant(ConstantExpression node)
        {
            if (node == source) Visits++;
            return base.VisitConstant(node);
        }
    }

    [TestMethod]
    public void StandardizationKeepsMinAndMaxComparersIntact()
    {
        var values = new[] { "b", "A" }.AsQueryable();
        Expression<Func<string>> min = () => values.Min(StringComparer.OrdinalIgnoreCase);
        Expression<Func<string>> max = () => values.Max(StringComparer.OrdinalIgnoreCase);
        var visitor = new StandardizeQueryExpressionVisitor();
        visitor.Visit(min).ShouldBeSameAs(min);
        visitor.Visit(max).ShouldBeSameAs(max);
    }

    [TestMethod]
    public void MinAndMaxPreserveNullableAndNonNumericSelectorTypes()
    {
        using var db = new DbContext();
        var rows = db.Query<Inventory>().AsNoTracking();
        rows.Min(x => x.Limit).ShouldBe(1);
        rows.Max(x => x.Limit).ShouldBe(1);
        rows.Min(x => x.Alias).ShouldBe("a");
        rows.Max(x => x.Alias).ShouldBe("d");
    }

    [TestMethod]
    public void UsesTheSameConstantsAndNullableDefaultsAsTheGetter()
    {
        using var db = new DbContext();
        var rows = db.Query<Inventory>().AsNoTracking();
        var actual = rows.Where(x => x.EffectiveLimit > 1)
            .OrderBy(x => x.Adjustment).Select(x => x.Adjustment).ToList();
        actual.ShouldBe([-6, -3, 0]);
    }

    [TestMethod]
    public void SortsTheEntireSetBeforePagingAndRestoresTheDocument()
    {
        using var db = new DbContext();
        var rows = db.Query<Inventory>().AsNoTracking();
        var page = rows.OrderByDescending(x => x.Remaining).ThenBy(x => x.Alias).Skip(1).Take(2).ToList();
        page.Select(x => x.Code).ShouldBe(["a", "c"]);
        page.Select(x => x.Stock).ShouldBe([5, 8]);
        rows.OrderBy(x => x.Paused).ThenByDescending(x => x.Remaining).ThenByDescending(x => x.Code)
            .Select(x => x.Alias).ToList().ShouldBe(["c", "a", "b", "d"]);
    }

    [TestMethod]
    public async Task SortingByAnInterfaceAliasAndItsLengthUsesTheStoredCode()
    {
        await DB.Collection<Inventory>().UpdateOneAsync(x => x.Code == "d",
            Builders<Inventory>.Update.Set(x => x.Code, "dddd"));
        using var db = new DbContext();
        var rows = db.Query<IInventory>().AsNoTracking();
        rows.OrderBy(x => x.Alias).Take(2).Select(x => x.Alias).ToList().ShouldBe(["a", "b"]);
        rows.OrderByDescending(x => x.Alias.Length).ThenBy(x => x.Alias).Take(2)
            .Select(x => x.Alias).ToList().ShouldBe(["dddd", "a"]);
    }

    [TestMethod]
    public void RepeatedStoredPathsKeepTheirOrderingRulesInMixedSorts()
    {
        using var db = new DbContext();
        var rows = db.Query<Inventory>().AsNoTracking();
        Should.Throw<InvalidQueryException>(() => rows.OrderBy(x => x.Alias).ThenByDescending(x => x.Code).ToList());
        rows.OrderBy(x => x.Remaining).ThenBy(x => x.Code).ThenByDescending(x => x.Alias)
            .Select(x => x.Alias).ToList().ShouldBe(["b", "a", "c", "d"]);
    }

    [TestMethod]
    public void InterfaceAndCapturedValuesUseTheirOwnReceivers()
    {
        using var db = new DbContext();
        var captured = new Inventory { Stock = 3, Reserved = 1 };
        var rows = db.Query<IInventory>().AsNoTracking();
        rows.Count(x => x.Ready && x.Remaining == captured.Remaining).ShouldBe(2);
        rows.OrderByDescending(x => x.Remaining).Select(x => x.Alias).First().ShouldBe("d");
        rows.Where(x => x.Alias == "a").Select(x => x.Ready).ToList().Single().ShouldBeTrue();
    }

    [TestMethod]
    public void Logical_guards_skip_division_by_zero_in_filters_and_projections()
    {
        using var db = new DbContext();
        var rows = db.Query<Inventory>().AsNoTracking();
        rows.Count(x => x.HasCapacity).ShouldBe(3);
        rows.Count(x => x.CanAllocate).ShouldBe(4);
        rows.OrderBy(x => x.Code).Select(x => x.HasCapacity).ToList().ShouldBe([true, true, true, false]);
        rows.OrderBy(x => x.Code).Select(x => x.CanAllocate).ToList().ShouldBe([true, true, true, true]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Tracked_pages_keep_the_stored_sort_key_when_merging_edits(bool includeDraft)
    {
        await DB.Collection<Inventory>().UpdateOneAsync(x => x.Code == "a",
            Builders<Inventory>.Update.Set("saved_value", 77));
        using var db = new DbContext();
        db.Attach(new Inventory { Code = "z", Stock = 60 });
        var rows = db.Query<Inventory>();
        if (!includeDraft) rows = rows.Where(x => x.Code != "z");
        var sorted = rows.OrderByDescending(x => x.Stored).ThenBy(x => x.Code);
        string[] expected = includeDraft ? ["a", "z", "d", "c", "b"] : ["a", "d", "c", "b"];
        var pages = Enumerable.Range(0, expected.Length).Select(i => sorted.Skip(i).Take(1).Single().Code);
        pages.ToArray().ShouldBe(expected);
        sorted.ToList().Select(x => x.Code).ShouldBe(expected);
    }

    [TestMethod]
    public async Task Tracked_edits_use_the_getter_for_a_secondary_sort_over_mapped_values()
    {
        await DB.Collection<Inventory>().UpdateOneAsync(x => x.Code == "a",
            Builders<Inventory>.Update.Set("saved_value", 77));
        using var db = new DbContext();
        var rows = db.Query<Inventory>();
        var edited = rows.Single(x => x.Code == "b");
        edited.Stock = 60;
        var sorted = rows.OrderBy(x => x.Paused).ThenByDescending(x => x.Available);
        sorted.Take(1).Single().Code.ShouldBe("a");
        sorted.Skip(1).Take(1).Single().ShouldBeSameAs(edited);
        sorted.ToList().Select(x => x.Code).ShouldBe(["a", "b", "c", "d"]);
    }

    [TestMethod]
    public async Task ExplicitlyMappedGetterAlwaysReadsStoredValueInDatabase()
    {
        var collection = DB.Collection<Inventory>();
        await collection.UpdateOneAsync(x => x.Code == "a", Builders<Inventory>.Update.Set("saved_value", 77));
        using var db = new DbContext();
        var rows = db.Query<Inventory>().AsNoTracking();
        rows.Single(x => x.Stored == 77).Alias.ShouldBe("a");
        rows.Where(x => x.Code == "a").Select(x => x.Stored).ToList().Single().ShouldBe(77);
    }

    [TestMethod]
    public async Task RepeatedTrackedFiltersKeepExplicitlyMappedValues()
    {
        await DB.Collection<Inventory>().UpdateOneAsync(x => x.Code == "a",
            Builders<Inventory>.Update.Set("saved_value", 77));
        using var db = new DbContext();
        var rows = db.Query<Inventory>();
        var first = rows.Single(x => x.Stored == 77);
        first.Code.ShouldBe("a");
        first.Stored.ShouldBe(15);
        rows.Single(x => x.Stored == 77).ShouldBeSameAs(first);
    }

    [TestMethod]
    public async Task TrackedFiltersMergeLocalChangesWithoutRecheckingPersistedGetters()
    {
        await DB.Collection<Inventory>().UpdateOneAsync(x => x.Code == "a",
            Builders<Inventory>.Update.Set("saved_value", 77));
        using var db = new DbContext();
        var rows = db.Query<Inventory>();
        var edit = rows.Single(x => x.Code == "b");
        edit.Stock = 67;
        db.Attach(new Inventory { Code = "z", Stock = 67 });

        var matches = rows.Where(x => x.Stored == 77).OrderBy(x => x.Code);
        matches.Select(x => x.Code).ToList().ShouldBe(["a", "b", "z"]);
        matches.Skip(1).Take(1).Single().ShouldBeSameAs(edit);
        matches.Take(1).Where(x => x.Code == "b").Any().ShouldBeFalse();
        rows.AsNoTracking().Single(x => x.Stored == 77).Code.ShouldBe("a");
    }

    [TestMethod]
    public void TrackedChangesAreVisibleOnlyToTrackedQueries()
    {
        using var db = new DbContext();
        var row = db.Query<Inventory>().Single(x => x.Code == "a");
        row.Reserved = 5;
        db.Query<Inventory>().Where(x => x.Ready).Select(x => x.Code).ToList().ShouldBe(["c"]);
        db.Query<Inventory>().AsNoTracking().Count(x => x.Ready).ShouldBe(2);
    }

    [TestMethod]
    public void RejectsUnsupportedAndRecursiveGettersWithoutEvaluatingThem()
    {
        using var db = new DbContext();
        var rows = db.Query<Inventory>().AsNoTracking();
        Should.Throw<NotSupportedException>(() => rows.Count(x => x.Unsupported == 1))
            .Message.ShouldContain(nameof(Inventory.Unsupported));
        Should.Throw<NotSupportedException>(() => rows.Select(x => x.CycleA).ToList())
            .Message.ShouldContain(nameof(Inventory.CycleA));
    }
}
