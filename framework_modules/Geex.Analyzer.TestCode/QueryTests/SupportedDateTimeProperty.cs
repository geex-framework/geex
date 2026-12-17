using System.Collections.Generic;
using System.Linq;
using Geex.Analyzer.TestCode.QueryTests;

namespace Geex.Analyzer.TestCode.QueryTests
{
    public class SupportedDateTimePropertyTest
    {
        public void TestSupportedDateTimeProperties()
        {
            var list = new List<TestEntity>();
            
            var result = list.AsQueryable()
                .Where(x => x.CreatedDate.Year == 2023 && x.CreatedDate.Month == 6 && x.CreatedDate.Day == 15)
                .Where(x => x.CreatedDate.Hour == 14 && x.CreatedDate.Minute == 30 && x.CreatedDate.Second == 45)
                .Where(x => x.CreatedDate.Millisecond == 123 && x.CreatedDate.DayOfWeek == System.DayOfWeek.Thursday)
                .Where(x => x.CreatedDate.DayOfYear == 166 && x.CreatedDate.Date == new System.DateTime(2023, 6, 15))
                .Select(x => new
                {
                    Year = x.CreatedDate.Year,
                    Month = x.CreatedDate.Month,
                    Day = x.CreatedDate.Day,
                    Hour = x.CreatedDate.Hour,
                    Minute = x.CreatedDate.Minute,
                    Second = x.CreatedDate.Second
                });
        }
    }
}
