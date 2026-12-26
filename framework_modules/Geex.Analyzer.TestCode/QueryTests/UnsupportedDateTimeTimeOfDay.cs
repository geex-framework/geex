using System.Linq;
using Geex.Analyzer.TestCode.QueryTests;

namespace Geex.Analyzer.TestCode.QueryTests
{
    public class UnsupportedDateTimeTimeOfDayTest
    {
        public void TestDateTimeTimeOfDay(IQueryable<TestEntity> source)
        {
            // DateTime.TimeOfDay 在 Select 中不受支持 - 应该报告 GEEX004
            var result = source.Select(x => x.CreatedDate.TimeOfDay);
        }
    }
}
