using HotChocolate;
using Microsoft.Extensions.Logging.Abstractions;

namespace Geex.Tests.UnitTests;

public sealed class LoggingErrorFilterTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("Order not found.")]
    public void MissingRecordReturnsItsBusinessCodeAndPublicMessage(string? message)
    {
        var exception = new BusinessException(GeexExceptionType.NotFound, message: message);
        var error = ErrorBuilder.New().SetMessage("Unexpected Execution Error")
            .SetException(exception).SetExtension("detail", "internal").Build();
        var result = new LoggingErrorFilter(NullLoggerFactory.Instance).OnError(error);
        Assert.Equal(GeexExceptionType.NotFound.Value, result.Code);
        Assert.Equal(message ?? GeexExceptionType.NotFound.DefaultLogMessage, result.Message);
        Assert.False(result.Extensions?.ContainsKey("detail") ?? false);
    }

    [Fact]
    public void MissingOptionalLoggerDoesNotHideNotFound()
    {
        var error = ErrorBuilder.New().SetMessage("Unexpected Execution Error")
            .SetException(new BusinessException(GeexExceptionType.NotFound)).Build();
        var result = new LoggingErrorFilter(null).OnError(error);
        Assert.Equal(GeexExceptionType.NotFound.Value, result.Code);
    }

    [Fact]
    public void UnclassifiedExceptionsKeepTheGraphQlError()
    {
        var error = ErrorBuilder.New().SetMessage("Unexpected Execution Error")
            .SetException(new InvalidOperationException("internal")).Build();
        Assert.Same(error, new LoggingErrorFilter(NullLoggerFactory.Instance).OnError(error));
    }
}
