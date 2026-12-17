using System.Collections.Generic;
using System.Linq;
using Geex.Analyzer.TestCode.QueryTests;

namespace Geex.Analyzer.TestCode.QueryTests
{
    public class UnsupportedDateTimePropertyInWhereTest
    {
        public void TestDateTimePropertiesInWhere()
        {
            var list = new List<TestEntity>();
            
            // Year/Month/Day 可翻译为日期表达式, 只有 Kind 需要诊断.
            var result = list.AsQueryable()
                .Where(x => x.CreatedDate.Year == 2023)
                .Where(x => x.CreatedDate.Month > 6)
                .Where(x => x.CreatedDate.Day < 15)
                .Where(x => x.CreatedDate.Kind == System.DateTimeKind.Utc);
        }
    }
}
