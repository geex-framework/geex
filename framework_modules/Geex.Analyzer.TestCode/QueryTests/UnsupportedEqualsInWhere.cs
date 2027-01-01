using System.Linq;
using Geex.Analyzer.TestCode.QueryTests;

namespace Geex.Analyzer.TestCode.QueryTests
{
    public class UnsupportedEqualsInWhereTest
    {
        public void TestEqualsMethod(IQueryable<TestEntity> source)
        {
            // Equals 方法在 Where 中不受支持 - 应该报告 GEEX003
            var result = source.Where(x => x.Name.Equals("test"));
        }
    }
}
