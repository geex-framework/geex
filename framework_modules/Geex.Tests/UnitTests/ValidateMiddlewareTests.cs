using Geex.Validation;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Tests.UnitTests;

public sealed class ValidateMiddlewareTests
{
    public sealed class ProbeInput
    {
        public bool Fail
        {
            get => field ? throw new InvalidOperationException("Input is unavailable") : field;
            set;
        }
    }

    [Fact]
    public async Task UnreadableInputStopsTheResolverAndAPassingInputStillRunsIt()
    {
        var calls = 0;
        var executor = await new ServiceCollection().AddGraphQLServer()
            .AddQueryType(type => type.Name("Query").Field("check")
                .Argument("input", argument => argument.Type<InputObjectType<ProbeInput>>())
                .Type<BooleanType>()
                .Resolve(_ => { calls++; return true; }))
            .UseField<ValidateMiddleware>()
            .BuildRequestExecutorAsync();

        await using var rejected = await executor.ExecuteAsync("{ check(input: { fail: true }) }");
        var error = Assert.Single(rejected.ExpectQueryResult().Errors!);
        Assert.Equal("VALIDATION_MIDDLEWARE_ERROR", error.Code);
        Assert.StartsWith("Validation middleware error", error.Message);
        Assert.Equal(0, calls);
        Assert.Null(rejected.ExpectQueryResult().Data?["check"]);

        await using var accepted = await executor.ExecuteAsync("{ check(input: { fail: false }) }");
        Assert.Null(accepted.ExpectQueryResult().Errors);
        Assert.Equal(true, accepted.ExpectQueryResult().Data!["check"]);
        Assert.Equal(1, calls);
    }
}
