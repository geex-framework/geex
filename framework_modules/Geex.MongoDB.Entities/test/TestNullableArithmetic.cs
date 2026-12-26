using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass]
[DoNotParallelize]
public class TestNullableArithmetic
{
    public sealed class StockRow : EntityBase<StockRow>
    {
        public int Key { get; set; }
        public int? Stock { get; set; }
        [BsonIgnoreIfNull]
        public long? Units { get; set; }
        public double? Estimate { get; set; }
        [BsonRepresentation(BsonType.String)]
        public int LegacyCode { get; set; } = 42;
        public int? Pairs => Stock / 2;
        public long? Batches => Units / 2;
        public int? Rounded => (int?)Estimate;
        public long? RoundedLong => (long?)Estimate;
        public double? Ratio => Stock / 2.0;
    }

    [TestInitialize]
    public async Task Seed()
    {
        var collection = DB.Collection<StockRow>();
        await collection.DeleteManyAsync(x => true);
        await collection.InsertManyAsync(new int?[] { 5, 4, -5, -4, null }.Select((stock, index) =>
            new StockRow { Key = index, Stock = stock, Units = stock, Estimate = stock / 2.0 }));
    }

    [TestMethod]
    public async Task LongDivisionDoesNotRoundBeforeTruncation()
    {
        const long units = 9_007_199_254_740_995L;
        await DB.Collection<StockRow>().InsertManyAsync([
            new StockRow { Key = 5, Units = units },
            new StockRow { Key = 6, Units = -units },
            new StockRow { Key = 7, Units = long.MaxValue },
            new StockRow { Key = 8, Units = long.MinValue }
        ]);

        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking().Where(row => row.Key >= 5);
        rows.OrderBy(row => row.Key).Select(row => row.Batches).ToList()
            .ShouldBe([units / 2, -units / 2, long.MaxValue / 2, long.MinValue / 2]);
        rows.Single(row => row.Batches == units / 2).Key.ShouldBe(5);
    }

    [TestMethod]
    public void LiftedRangeComparisonsExcludeNullOnEitherSide()
    {
        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking();
        rows.Count(row => row.Pairs < 0).ShouldBe(2);
        rows.Count(row => row.Batches <= -2).ShouldBe(2);
        rows.Count(row => row.Units < 0).ShouldBe(2);
        rows.Count(row => 0 > row.Rounded).ShouldBe(2);
        rows.Count(row => -2 >= row.RoundedLong).ShouldBe(2);
        rows.Count(row => row.Pairs == null).ShouldBe(1);
        rows.Count(row => !(row.Pairs < 0)).ShouldBe(3);
        rows.OrderBy(row => row.Key).Select(row => row.Pairs <= row.Rounded).ToList()
            .ShouldBe([true, true, true, true, false]);
    }

    [TestMethod]
    public void LiftingAnIntegerPreservesItsMappedRepresentation()
    {
        using var db = new DbContext();
        db.Query<StockRow>().AsNoTracking().Select(row => (int?)row.LegacyCode).First().ShouldBe(42);
    }

    [TestMethod]
    public void LiftedIntegerDivisionPreservesTiesBeforePaging()
    {
        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking();
        rows.Count(row => row.Pairs == 2).ShouldBe(2);
        rows.Count(row => row.Batches == -2).ShouldBe(2);
        rows.Where(row => row.Stock != null).OrderBy(row => row.Pairs).ThenBy(row => row.Key)
            .Skip(1).Take(2).Select(row => row.Key).ToList().ShouldBe([3, 0]);
        rows.OrderBy(row => row.Key).Select(row => row.Pairs).ToList().ShouldBe([2, 2, -2, -2, null]);
        rows.OrderBy(row => row.Key).Select(row => row.Ratio).ToList().ShouldBe([2.5, 2, -2.5, -2, null]);
    }

    [TestMethod]
    public void LiftedConversionsTruncateTowardsZeroAndPreserveNull()
    {
        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking();
        rows.Count(row => row.Rounded == -2).ShouldBe(2);
        rows.Count(row => row.RoundedLong == 2).ShouldBe(2);
        rows.OrderBy(row => row.Key).Select(row => row.RoundedLong).ToList().ShouldBe([2L, 2L, -2L, -2L, null]);
    }
}
