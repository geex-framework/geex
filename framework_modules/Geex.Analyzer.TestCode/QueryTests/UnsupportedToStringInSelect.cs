using System.Linq;
using Geex.Analyzer.TestCode.QueryTests;

namespace Geex.Analyzer.TestCode.QueryTests
{
    public class UnsupportedToStringInSelectTest
    {
        public void TestToStringInSelect(IQueryable<TestEntity> source)
        {
            var result = source.Select(x => x.Age.ToString());
        }
    }
}
