using System.Linq;
using Geex.Analyzer.TestCode.QueryTests;

namespace Geex.Analyzer.TestCode.QueryTests
{
    public class UnsupportedGetHashCodeInWhereTest
    {
        public void TestGetHashCode(IQueryable<TestEntity> source)
        {
            var result = source.Where(x => x.Name.GetHashCode() > 100);
        }
    }
}
