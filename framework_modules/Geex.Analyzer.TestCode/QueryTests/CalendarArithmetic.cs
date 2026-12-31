using System;
using System.Linq;

namespace Geex.Analyzer.TestCode.QueryTests;

public class CalendarArithmetic
{
    public void Project(IQueryable<TestEntity> source, DateTime today, int count)
    {
        _ = source.Select(x => x.CreatedDate.AddMonths(1));
        _ = source.Select(x => x.CreatedDate.AddMonths(count));
        _ = source.Select(x => x.CreatedDate.AddMonths(x.Age));
        _ = source.Select(x => x.CreatedDate.AddYears(1));
        _ = source.Select(x => x.CreatedDate.AddYears(count));
        _ = source.Select(x => x.CreatedDate.AddYears(x.Age));
        _ = source.Where(x => today.AddMonths(x.Age) <= x.CreatedDate);
        _ = source.Where(x => x.CreatedDate <= today.AddMonths(count).AddYears(1));
        _ = source.Select(x => x.CreatedDate.AddDays(1));
        _ = source.AsEnumerable().Select(x => x.CreatedDate.AddMonths(count));
    }
}
