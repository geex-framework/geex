using Geex.Validation;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Geex.Tests.UnitTests;

public sealed class ValidateMiddlewareTests
{
    public sealed class MissingLimit
    {
        [Validate(nameof(ValidateRule.LengthMax), "编码过长")]
        public string Code { get; set; } = "";
    }

    public sealed class InvalidLimit
    {
        [Validate(nameof(ValidateRule.LengthMax), ["ten"])]
        public string Code { get; set; } = "";
    }

    public sealed class ValidLimit
    {
        [Validate(nameof(ValidateRule.LengthMax), [10], "编码过长")]
        public string Code { get; set; } = "";
    }

    private static Task<IRequestExecutor> Build<T>() where T : class =>
        new ServiceCollection().AddGraphQLServer()
            .AddDirectiveType<ValidateDirective.ValidateDirectiveType>()
            .TryAddTypeInterceptor<ValidateAttributeTypeInterceptor>()
            .AddQueryType(type => type.Name("Query").Field("check")
                .Argument("input", argument => argument.Type<InputObjectType<T>>())
                .Argument("label", argument => argument.Type<StringType>().Validate(ValidateRule.LengthMax(3)))
                .Type<BooleanType>().Resolve(_ => true))
            .UseField<ValidateMiddleware>()
            .BuildRequestExecutorAsync().AsTask();

    [Fact]
    public async Task MalformedAttributesFailDuringSchemaConstruction()
    {
        foreach (var build in new Func<Task<IRequestExecutor>>[] { Build<MissingLimit>, Build<InvalidLimit> })
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(build);
            Assert.Contains("Code", error.ToString());
            Assert.Contains("LengthMax", error.ToString());
            Assert.Contains("maxLength", error.ToString());
        }
    }

    [Fact]
    public async Task ArgumentErrorsPrecedeNestedErrorsEvenWhenTheObjectIsFirst()
    {
        var executor = await Build<ValidLimit>();
        await using var result = await executor.ExecuteAsync("""
            { check(input: { code: "12345678901" }, label: "long") }
            """);
        Assert.Collection(result.ExpectQueryResult().Errors!,
            error => Assert.Equal("argument 'label'", error.Extensions!["fieldPath"]),
            error => Assert.Equal("argument 'input'.code", error.Extensions!["fieldPath"]));
        Assert.Null(result.ExpectQueryResult().Data?["check"]);
    }

    [Fact]
    public async Task LengthLimitRejectsOnlyValuesExceedingTheBound()
    {
        var executor = await Build<ValidLimit>();
        await using var valid = await executor.ExecuteAsync("{ check(input: { code: \"1234567890\" }) }");
        Assert.Equal(true, valid.ExpectQueryResult().Data!["check"]);
        await using var invalid = await executor.ExecuteAsync("{ check(input: { code: \"12345678901\" }) }");
        var error = Assert.Single(invalid.ExpectQueryResult().Errors!);
        Assert.Equal(ValidateRule.ValidationErrorCode, error.Code);
        Assert.Contains("code", error.Message);
        Assert.NotEqual(ValidationResult.Success, new ValidateAttribute("StrongPassword").ToDirective().Rule.Validate("password"));
    }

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
