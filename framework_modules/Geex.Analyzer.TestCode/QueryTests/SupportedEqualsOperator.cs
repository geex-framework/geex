using System.Linq;
using Geex.Analyzer.TestCode.QueryTests;

namespace Geex.Analyzer.TestCode.QueryTests
{
    public class SupportedEqualsOperatorTest
    {
        public void TestEqualsOperator(IQueryable<TestEntity> source)
        {
            // == 运算符是支持的，不应该报告任何诊断
            var result = source.Where(x => x.Name == "test");
        }
    }
}
