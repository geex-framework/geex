using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Geex.Gql;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Types;
using HotChocolate.Types.Pagination;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Shouldly;
using BsonType = MongoDB.Bson.BsonType;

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
        [BsonIgnoreIfNull]
        public DateTime? ClosedAt { get; set; }
        public DateTime? ReviewedAt { get; set; }
        [BsonIgnoreIfNull]
        public string? Reference { get; set; }
        public bool IsOpen => ClosedAt == null;
        public bool ClosedBeforeReview => !IsOpen && ReviewedAt == null;
        [BsonRepresentation(BsonType.Int64)]
        public uint Quantity { get; set; }
        public uint? Available { get; set; }
        public uint Packs => Quantity / 2u;
        public uint? AvailablePacks => Available / 2u;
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
    public async Task EqualityTreatsMissingFieldsAsNullInGettersAndPredicates()
    {
        var collection = DB.Collection<StockRow>();
        var date = new DateTime(2026, 5, 6, 12, 0, 0, DateTimeKind.Utc);
        await collection.UpdateOneAsync(x => x.Key == 1, Builders<StockRow>.Update.Set(x => x.ClosedAt, null));
        await collection.UpdateManyAsync(x => x.Key >= 2, Builders<StockRow>.Update.Set(x => x.ClosedAt, date));
        await collection.UpdateOneAsync(x => x.Key == 4, Builders<StockRow>.Update.Set(x => x.ReviewedAt, date));
        (await collection.CountDocumentsAsync(Builders<StockRow>.Filter.Exists(x => x.ClosedAt, false))).ShouldBe(1);

        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking().OrderBy(x => x.Key);
        rows.ToList().Where(x => x.IsOpen).Select(x => x.Key).ShouldBe([0, 1]);
        rows.Where(x => x.IsOpen).Select(x => x.Key).ToList().ShouldBe([0, 1]);
        rows.Where(x => null != x.ClosedAt).Select(x => x.Key).ToList().ShouldBe([2, 3, 4]);
        rows.Where(x => x.ClosedBeforeReview).Select(x => x.Key).ToList().ShouldBe([2, 3]);
        rows.Select(x => x.ClosedAt == x.ReviewedAt).ToList().ShouldBe([true, true, false, false, true]);
        rows.Count(x => x.ClosedAt != x.ReviewedAt).ShouldBe(2);
        DateTime?[] dates = [null];
        rows.Where(x => dates.Contains(x.ClosedAt)).Select(x => x.Key).ToList().ShouldBe([0, 1]);
    }

    [TestMethod]
    public async Task HasValueDistinguishesZeroFromMissingAndExplicitNull()
    {
        var collection = DB.Collection<StockRow>();
        await collection.UpdateOneAsync(x => x.Key == 1, Builders<StockRow>.Update.Set(x => x.Units, null));
        await collection.UpdateOneAsync(x => x.Key == 3, Builders<StockRow>.Update.Set(x => x.Units, 0L));
        (await collection.CountDocumentsAsync(Builders<StockRow>.Filter.Exists(x => x.Units, false))).ShouldBe(1);

        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking().OrderBy(x => x.Key);
        rows.Where(x => x.Units.HasValue).Select(x => x.Key).ToList().ShouldBe([0, 2, 3]);
        rows.Where(x => !x.Units.HasValue).Select(x => x.Key).ToList().ShouldBe([1, 4]);
        rows.Select(x => x.Units.HasValue).ToList().ShouldBe([true, false, true, true, false]);
        rows.Where(x => x.Units.HasValue).Select(x => x.Units!.Value).ToList().ShouldBe([5L, -5L, 0L]);
    }

    [TestMethod]
    public void HasValueOrdersMissingFieldsBeforePaging()
    {
        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking();
        rows.OrderBy(x => x.Units.HasValue).ThenBy(x => x.Key).Skip(1).Take(2)
            .Select(x => x.Key).ToList().ShouldBe([0, 1]);
    }

    [TestMethod]
    public async Task HasValueEvaluatesComputedZeroAsPresent()
    {
        await DB.Collection<StockRow>().InsertOneAsync(new StockRow { Key = 5, Stock = 1 });
        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking();
        rows.OrderBy(x => x.Key).Select(x => x.Pairs.HasValue).ToList()
            .ShouldBe([true, true, true, true, false, true]);
        rows.Count(x => x.Pairs.HasValue).ShouldBe(5);
        rows.OrderByDescending(x => x.Pairs.HasValue).ThenBy(x => x.Pairs).ThenBy(x => x.Key)
            .Skip(1).Take(3).Select(x => x.Key).ToList().ShouldBe([3, 5, 0]);
    }

    [TestMethod]
    public void GuardedValueProjectsTheComputedResult()
    {
        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking().Where(x => x.Pairs != null);
        rows.OrderBy(x => x.Key).Select(x => x.Pairs!.Value).ToList().ShouldBe([2, 2, -2, -2]);
    }

    [TestMethod]
    public async Task MissingStringComparedWithNullDoesNotMatchEmptyOrOrdinaryStrings()
    {
        var collection = DB.Collection<StockRow>();
        await collection.UpdateOneAsync(x => x.Key == 1, Builders<StockRow>.Update.Set(x => x.Reference, null));
        await collection.UpdateOneAsync(x => x.Key == 2, Builders<StockRow>.Update.Set(x => x.Reference, ""));
        await collection.UpdateManyAsync(x => x.Key >= 3, Builders<StockRow>.Update.Set(x => x.Reference, "ready"));

        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking().OrderBy(x => x.Key);
        rows.Where(x => x.Reference == null).Select(x => x.Key).ToList().ShouldBe([0, 1]);
        rows.Where(x => x.Reference != null).Select(x => x.Key).ToList().ShouldBe([2, 3, 4]);
        rows.Where(x => x.Reference != "ready").Select(x => x.Key).ToList().ShouldBe([0, 1, 2]);
    }

    [TestMethod]
    public async Task GraphQlFiltersMissingDatesBeforeCountingAndPaging()
    {
        await DB.Collection<StockRow>().UpdateManyAsync(x => x.Key < 2,
            Builders<StockRow>.Update.Set(x => x.ClosedAt, new DateTime(2026, 5, 6, 0, 0, 0, DateTimeKind.Utc)));
        using var db = new DbContext();
        var executor = await new ServiceCollection().AddGraphQLServer()
            .AddFiltering<GeexFilterConvention>()
            .AddType(new ObjectType<StockRow>(type =>
            {
                type.BindFieldsExplicitly();
                type.Field(x => x.Key);
            }))
            .AddQueryType(type => type.Name("Query").Field("stock")
                .UseOffsetPaging<ObjectType<StockRow>>(options: new PagingOptions { IncludeTotalCount = true })
                .UseFiltering<StockRow>(fields =>
                {
                    fields.BindFieldsExplicitly();
                    fields.Field(x => x.IsOpen);
                })
                .Resolve(_ => db.Query<StockRow>().AsNoTracking().OrderBy(x => x.Key)))
            .BuildRequestExecutorAsync();
        var response = JsonNode.Parse((await executor.ExecuteAsync("""
            { stock(filter: { isOpen: { eq: true } }, skip: 1, take: 1) { totalCount items { key } } }
            """)).ToJson())!;
        response["errors"].ShouldBeNull(response.ToJsonString());
        var page = response["data"]!["stock"]!;
        page["totalCount"]!.GetValue<int>().ShouldBe(3);
        page["items"]![0]!["key"]!.GetValue<int>().ShouldBe(3);
    }

    [TestMethod]
    public async Task UnsignedDivisionPreservesTiesAndNullBeforePaging()
    {
        await DB.Collection<StockRow>().InsertManyAsync([
            new StockRow { Key = 5, Quantity = 5, Available = 5 },
            new StockRow { Key = 6, Quantity = 4, Available = 4 },
            new StockRow { Key = 7, Quantity = 1, Available = null },
            new StockRow { Key = 8, Quantity = uint.MaxValue, Available = 0 }
        ]);

        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking().Where(x => x.Key >= 5);
        rows.Count(x => x.Packs == 2u).ShouldBe(2);
        rows.Count(x => x.AvailablePacks == 2u).ShouldBe(2);
        rows.OrderBy(x => x.Packs).ThenBy(x => x.Key).Skip(1).Take(2).Select(x => x.Key)
            .ToList().ShouldBe([5, 6]);
        rows.OrderBy(x => x.Key).Select(x => x.Packs).ToList().ShouldBe([2u, 2u, 0u, 2_147_483_647u]);
        rows.OrderBy(x => x.Key).Select(x => x.AvailablePacks).ToList().ShouldBe([2u, 2u, null, 0u]);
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
