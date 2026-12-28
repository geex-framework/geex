using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Driver;
using Shouldly;
using StockRow = MongoDB.Entities.Tests.TestNullableArithmetic.StockRow;

namespace MongoDB.Entities.Tests;

[TestClass, DoNotParallelize]
public sealed class TestScalarProjection
{
    [TestInitialize]
    public async Task Seed()
    {
        var collection = DB.Collection<StockRow>();
        await collection.DeleteManyAsync(x => true);
        await collection.InsertManyAsync([
            new StockRow { Key = 0 },
            new StockRow { Key = 1, Units = 0 },
            new StockRow { Key = 2, Units = -5, Reference = "" },
            new StockRow { Key = 3, Units = -4, Reference = "ready" },
            new StockRow { Key = 4, Reference = "ready" }
        ]);

        // Inserts omit null members. Store one explicit BSON null alongside each missing field.
        var update = Builders<StockRow>.Update;
        await collection.UpdateOneAsync(x => x.Key == 0, update.Set(x => x.Units, null));
        await collection.UpdateOneAsync(x => x.Key == 1, update.Set(x => x.Reference, null));
    }

    [TestMethod]
    public async Task MissingAndExplicitNullMaterializeIdenticallyOnEntities()
    {
        var collection = DB.Collection<StockRow>();
        var filter = Builders<StockRow>.Filter;
        (await collection.CountDocumentsAsync(filter.Exists(x => x.Reference, false))).ShouldBe(1);
        (await collection.CountDocumentsAsync(filter.Exists(x => x.Units, false))).ShouldBe(1);

        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking().OrderBy(x => x.Key).ToList();
        rows.Select(x => x.Reference).ShouldBe([null, null, "", "ready", "ready"]);
        rows.Select(x => x.Units).ShouldBe([null, 0L, -5L, -4L, null]);
    }

    [TestMethod]
    public void StringProjectionReadsMissingFieldsInEitherOrder()
    {
        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking();
        rows.OrderByDescending(x => x.Key).Select(x => x.Reference).ToList().ShouldBe(["ready", "ready", "", null, null]);
        rows.OrderBy(x => x.Key).Select(x => x.Reference).ToList().ShouldBe([null, null, "", "ready", "ready"]);
    }

    [TestMethod]
    public void NullableProjectionReadsMissingFieldsInEitherOrder()
    {
        using var db = new DbContext();
        var rows = db.Query<StockRow>().AsNoTracking();
        rows.OrderBy(x => x.Key).Select(x => x.Units).ToList().ShouldBe([null, 0L, -5L, -4L, null]);
        rows.OrderByDescending(x => x.Key).Select(x => x.Units).ToList().ShouldBe([null, -4L, -5L, 0L, null]);
    }

    [TestMethod]
    public void DistinctStringsKeepOneNullAndTheEmptyString()
    {
        using var db = new DbContext();
        db.Query<StockRow>().AsNoTracking().Select(x => x.Reference).Distinct().OrderByDescending(x => x)
            .ToList().ShouldBe(["ready", "", null]);
    }

    [TestMethod]
    public void DistinctNullableNumbersKeepOneNullAndZero()
    {
        using var db = new DbContext();
        db.Query<StockRow>().AsNoTracking().Select(x => x.Units).Distinct().OrderByDescending(x => x)
            .ToList().ShouldBe([0L, -4L, -5L, null]);
    }

    [TestMethod]
    public void DistinctObjectProjectionMergesMissingAndNullStrings()
    {
        using var db = new DbContext();
        db.Query<StockRow>().AsNoTracking().Select(x => new { x.Reference }).Distinct().Count().ShouldBe(3);
    }

    public sealed record Quantity(long? Units);

    [TestMethod]
    public void DistinctObjectProjectionMergesMissingAndNullConstructorArguments()
    {
        using var db = new DbContext();
        db.Query<StockRow>().AsNoTracking().Select(x => new Quantity(x.Units)).Distinct().Count().ShouldBe(4);
    }

    [TestMethod]
    public void DistinctObjectProjectionMergesMissingAndNullMemberAssignments()
    {
        using var db = new DbContext();
        db.Query<StockRow>().AsNoTracking().Select(x => new StockRow { Units = x.Units }).Distinct().Count().ShouldBe(4);
    }

    [TestMethod]
    public void DistinctStringCountIncludesNullOnce()
    {
        using var db = new DbContext();
        db.Query<StockRow>().AsNoTracking().Select(x => x.Reference).Distinct().Count().ShouldBe(3);
    }

    [TestMethod]
    public void DistinctNullableNumberCountIncludesNullOnce()
    {
        using var db = new DbContext();
        db.Query<StockRow>().AsNoTracking().Select(x => x.Units).Distinct().Count().ShouldBe(4);
    }
}
