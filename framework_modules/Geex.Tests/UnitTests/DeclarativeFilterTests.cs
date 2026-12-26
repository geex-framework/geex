using System.Text.Json.Nodes;

using Geex.Gql;

using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Types;
using HotChocolate.Types.Pagination;

using Microsoft.Extensions.DependencyInjection;

using Shouldly;

namespace Geex.Tests.UnitTests;

public sealed class DeclarativeFilterTests
{
    public sealed record Row(int Number)
    {
        public bool InRange => Number <= 4;
        public bool Even => Number % 2 == 0;
        public string? Label => Number == 2 ? null : $"row {Number}";
    }

    private static async Task<JsonNode> Execute(string arguments, int limit, int? number = null,
        Dictionary<string, object>? filter = null)
    {
        var rows = Enumerable.Range(1, 8).Select(n => new Row(n)).AsQueryable();
        var executor = await new ServiceCollection()
            .AddSingleton(new GeexCoreModuleOptions { MaxPostFilterCandidates = limit })
            .AddGraphQLServer()
            .ModifyRequestOptions(options => options.IncludeExceptionDetails = true)
            .AddFiltering<GeexFilterConvention>()
            .AddSorting<GeexSortConvention>()
            .AddQueryType(type => type.Name("Query").Field("rows")
                .UseOffsetPaging<ObjectType<Row>>(options: new PagingOptions { IncludeTotalCount = true })
                .UseFiltering<Row>(fields =>
                {
                    fields.BindFieldsExplicitly();
                    fields.Field(x => x.Number);
                    fields.Field(x => x.InRange);
                    fields.PostFilterField(x => x.Even).Name("isEven");
                    fields.PostFilterField(x => x.Label);
                })
                .UseSorting<Row>(fields =>
                {
                    fields.BindFieldsExplicitly();
                    fields.Field(x => x.Number);
                })
                .Resolve(_ => rows.Where(x => x.Number < 8)))
            .BuildRequestExecutorAsync();
        var operation = filter != null ? "query($filter: RowFilterInput!)"
            : number == null ? "query" : "query($n: Int!)";
        var request = QueryRequestBuilder.New().SetQuery(
            operation + " { rows(" + arguments + ") { items { number } totalCount pageInfo { hasNextPage } } }");
        if (number != null) request.SetVariableValue("n", number.Value);
        if (filter != null) request.SetVariableValue("filter", filter);
        var response = await executor.ExecuteAsync(request.Create());
        return JsonNode.Parse(response.ToJson())!;
    }

    [Theory]
    [InlineData("take: 1", 7)]
    [InlineData("filter: { number: { gt: 1 } }", 6)]
    [InlineData("filter: { inRange: { eq: false } }", 3)]
    public async Task OrdinaryAndComputedFiltersKeepQueryablePath(string arguments, int expected)
    {
        var response = await Execute(arguments, 1);
        response["errors"].ShouldBeNull(response.ToJsonString());
        response["data"]!["rows"]!["totalCount"]!.GetValue<int>().ShouldBe(expected);
    }

    [Fact]
    public async Task PushesConjunctsButPreservesMixedOrAndResolverScope()
    {
        var response = await Execute("""
            filter: { and: [
              { number: { gte: $n } }
              { or: [{ inRange: { eq: true } }, { isEven: { eq: true } }] }
            ] }
            sort: [{ number: descend }] skip: 1 take: 1
            """, 5, 3);
        response["errors"].ShouldBeNull(response.ToJsonString());
        var page = response["data"]!["rows"]!;
        page["totalCount"]!.GetValue<int>().ShouldBe(3);
        page["items"]!.AsArray().Single()!["number"]!.GetValue<int>().ShouldBe(4);
        page["pageInfo"]!["hasNextPage"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task NullStringAndRenamedFieldsUseFilterOperators()
    {
        var response = await Execute("""
            filter: { label: { contains: "row" }, isEven: { eq: true } }
            """, 7);
        response["errors"].ShouldBeNull(response.ToJsonString());
        response["data"]!["rows"]!["items"]!.AsArray()
            .Select(item => item!["number"]!.GetValue<int>()).ShouldBe([4, 6]);
    }

    [Fact]
    public async Task AcceptsTheWholeFilterAsAVariable()
    {
        var response = await Execute("filter: $filter", 3, filter: new()
        {
            ["inRange"] = new Dictionary<string, object> { ["eq"] = false },
            ["isEven"] = new Dictionary<string, object> { ["eq"] = false }
        });
        response["errors"].ShouldBeNull(response.ToJsonString());
        response["data"]!["rows"]!["items"]!.AsArray()
            .Select(item => item!["number"]!.GetValue<int>()).ShouldBe([5, 7]);
    }

    [Theory]
    [InlineData("and: { isEven: { eq: true } }")]
    [InlineData("or: { isEven: { eq: true } }")]
    [InlineData("and: [{ and: [{ isEven: { eq: true } }] }]")]
    public async Task LogicalWrappersDoNotSkipTheLimit(string filter)
    {
        var response = await Execute("filter: { " + filter + " }", 6);
        var error = response["errors"]?.AsArray().Single()?["extensions"];
        (error?["code"]?.GetValue<string>()).ShouldBe("POST_FILTER_LIMIT_EXCEEDED", response.ToJsonString());
    }

    [Fact]
    public async Task RejectsOversizeCandidatesEvenForSmallPages()
    {
        var response = await Execute("take: 1 filter: { isEven: { eq: true } }", 6);
        var error = response["errors"]!.AsArray().Single()!["extensions"]!;
        error["code"]!.GetValue<string>().ShouldBe("POST_FILTER_LIMIT_EXCEEDED");
        error["limit"]!.GetValue<int>().ShouldBe(6);
    }
}
