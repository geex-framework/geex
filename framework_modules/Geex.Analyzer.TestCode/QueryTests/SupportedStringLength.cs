using System.Linq;
using Geex.Analyzer.TestCode.QueryTests;

namespace Geex.Analyzer.TestCode.QueryTests
{
    public class SupportedStringLengthTest
    {
        public void TestStringLength(IQueryable<TestEntity> source)
        {
            // String.Length 属性在 Select 中是支持的
            var result = source.Select(x => new { Name = x.Name, Length = x.Name.Length });
        }
    }
}
