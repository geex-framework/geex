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
public class TestQueryScalarArithmetic
{
    public sealed class Interval : EntityBase<Interval>
    {
        public DateTime Start { get; set; }
        public DateTime Finish { get; set; }
        public DateTime? From { get; set; }
        public DateTime? Until { get; set; }
        public DateTimeOffset Begin { get; set; }
        public DateTimeOffset End { get; set; }
        public DateTimeOffset? First { get; set; }
        public DateTimeOffset? Last { get; set; }
        public float Price { get; set; }
        public TimeSpan Elapsed => Finish - Start;
        public TimeSpan? Duration => Until - From;
        public TimeSpan OffsetElapsed => End - Begin;
        public TimeSpan? OffsetDuration => Last - First;
        public DateTime? Next => Until + Duration;
        public DateTimeOffset? Previous => First - OffsetDuration;
        public float Discount => Price * 0.5f;
    }

    private static readonly DateTimeOffset Origin = new(2026, 5, 6, 12, 0, 0, TimeSpan.FromHours(8));

    [TestInitialize]
    public async Task Seed()
    {
        var collection = DB.Collection<Interval>();
        await collection.DeleteManyAsync(_ => true);
        await collection.InsertManyAsync(new int?[] { -2, 1, 2, null }.Select(minutes =>
        {
            var end = Origin.AddMinutes(minutes ?? 0).ToOffset(TimeSpan.FromHours(-4));
            return new Interval
            {
                Start = Origin.UtcDateTime, Finish = end.UtcDateTime,
                From = Origin.UtcDateTime, Until = minutes.HasValue ? end.UtcDateTime : null,
                Begin = Origin, End = end, First = Origin, Last = minutes.HasValue ? end : null,
                Price = minutes ?? 0
            };
        }));
    }

    [TestMethod]
    public void NullableDatesCompareDurationsInTicks()
    {
        using var db = new DbContext();
        var rows = db.Query<Interval>().AsNoTracking();
        var minute = TimeSpan.FromMinutes(1);
        rows.Count(x => x.Elapsed > minute).ShouldBe(1);
        rows.Count(x => x.Duration > minute).ShouldBe(1);
        rows.Count(x => x.Duration == minute).ShouldBe(1);
        rows.Count(x => x.Duration < -minute).ShouldBe(1);
        rows.Count(x => x.Duration == null).ShouldBe(1);
        rows.OrderBy(x => x.Duration).Select(x => x.Duration).ToList()
            .ShouldBe([null, -minute - minute, minute, minute + minute]);
    }

    [TestMethod]
    public void OffsetDatesCompareInstantsAcrossOffsets()
    {
        using var db = new DbContext();
        var rows = db.Query<Interval>().AsNoTracking();
        var minute = TimeSpan.FromMinutes(1);
        rows.Count(x => x.OffsetElapsed > minute).ShouldBe(1);
        rows.Count(x => x.OffsetDuration > minute).ShouldBe(1);
        rows.Count(x => x.OffsetDuration == minute).ShouldBe(1);
        rows.Count(x => x.OffsetDuration < -minute).ShouldBe(1);
        rows.Count(x => x.OffsetDuration == null).ShouldBe(1);
        rows.OrderBy(x => x.OffsetDuration).Select(x => x.OffsetDuration).ToList()
            .ShouldBe([null, -minute - minute, minute, minute + minute]);
    }

    [TestMethod]
    public void AddingAndSubtractingDurationsUseBsonMilliseconds()
    {
        using var db = new DbContext();
        var rows = db.Query<Interval>();
        var minute = TimeSpan.FromMinutes(1);
        var next = Origin.AddMinutes(4).UtcDateTime;
        var previous = Origin.AddMinutes(-2);
        rows.Count(x => x.Next == next).ShouldBe(1);
        rows.Count(x => x.Previous == previous).ShouldBe(1);
        rows.Count(x => x.From + minute == x.Until).ShouldBe(1);
        rows.Count(x => x.Last - minute == x.First).ShouldBe(1);
        rows.Count(x => x.Previous == null).ShouldBe(1);
    }

    [TestMethod]
    public void DateMemberDeterminesThePageBeforeProjection()
    {
        using var db = new DbContext();
        var rows = db.Query<Interval>().AsNoTracking();
        rows.OrderBy(x => x.Finish.Minute).ThenByDescending(x => x.Price).Skip(1).Take(2)
            .Select(x => x.Price).ToList().ShouldBe([1f, 2f]);
    }

    [TestMethod]
    public void DurationMemberBreaksTiesBetweenStoredSortKeys()
    {
        using var db = new DbContext();
        var rows = db.Query<Interval>().AsNoTracking();
        var page = rows.OrderBy(x => x.Start).ThenByDescending(x => x.Elapsed.TotalMinutes)
            .ThenBy(x => x.Price).Skip(1).Take(2).ToList();
        page.Select(x => x.Price).ShouldBe([1f, 0f]);
        page.Select(x => x.Elapsed.TotalMinutes).ShouldBe([1d, 0d]);
    }

    [TestMethod]
    public void ALocalEditMergesWithTheCorrectPersistedDateWindow()
    {
        using var db = new DbContext();
        var rows = db.Query<Interval>();
        var edited = rows.Single(x => x.Price == -2f);
        var firstPage = rows.OrderBy(x => x.Finish.Minute).ThenByDescending(x => x.Price).Take(2);
        edited.Finish = edited.Start.AddMinutes(1);
        firstPage.ToList().Select(x => x.Price).ShouldBe([0f, 1f]);
        edited.Finish = edited.Start;
        firstPage.ToList().Select(x => x.Price).ShouldBe([0f, -2f]);
    }

    [TestMethod]
    public void SinglePrecisionLiteralsWorkInGettersAndFilters()
    {
        using var db = new DbContext();
        db.Query<Interval>().AsNoTracking().Count(x => x.Discount > 0.5f).ShouldBe(1);
    }
}
