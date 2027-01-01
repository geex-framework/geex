using System.Text.Json;
using Geex.Json;
using HotChocolate.Language;
using Shouldly;
using Xunit;

namespace Geex.Tests.UnitTests;

public class ValueNodeJsonConverterTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new ValueNodeJsonConverter() },
    };

    [Theory]
    [InlineData(42, "42")]
    [InlineData(2147483647, "2147483647")]
    [InlineData(-2147483648, "-2147483648")]
    public void 小整数仍序列化为原生数值(long input, string expected)
    {
        JsonSerializer.Serialize<IValueNode>(new IntValueNode(input), Options).ShouldBe(expected);
    }

    [Theory]
    [InlineData(2147483648L, "2147483648")]
    [InlineData(5000000000L, "5000000000")]
    [InlineData(-3000000000L, "-3000000000")]
    public void 超过Int32范围的金额整数不再溢出(long input, string expected)
    {
        JsonSerializer.Serialize<IValueNode>(new IntValueNode(input), Options).ShouldBe(expected);
    }

    [Fact]
    public void 大浮点金额按Decimal精度输出不丢分位()
    {
        JsonSerializer.Serialize<IValueNode>(new FloatValueNode(5000000000.25m), Options).ShouldBe("5000000000.25");
    }
}
