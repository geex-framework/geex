using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Geex.Analyzer.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Shouldly;
using Xunit;

namespace Geex.Analyzer.Tests;

public class QueryAnalyzerTests
{
    private static readonly ImmutableArray<MetadataReference> References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray();

    private static Document Fixture(AdhocWorkspace workspace, string body, string members = "")
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Geex;
            using MongoDB.Entities;
            using MongoDB.Bson.Serialization;
            using MongoDB.Bson.Serialization.Attributes;
            using HotChocolate.Data.Filters;
            using HotChocolate.Data.Sorting;
            using HotChocolate.Types;

            public sealed partial class Row : EntityBase<Row>
            {
                public int Number { get; set; }
                public DateTime Created { get; set; }
                public bool Ready => Number > 0;
                public bool Local => Check();
                private bool Check() => Number == 42;
                public bool Nested => Ready && Local;
                {{members}}
            }
            public static class Consumer
            {
                public static void Test(IQueryable<Row> query, IFilterInputTypeDescriptor<Row> filters,
                    ISortInputTypeDescriptor<Row> sorting, Row captured, bool enabled)
                {
                    {{body}}
                }
            }
            """;
        return workspace.AddProject("QueryFixture", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .WithMetadataReferences(References)
            .AddDocument("Queries.cs", SourceText.From(source));
    }

    private static async Task<Diagnostic[]> Analyze(Document document)
    {
        var compilation = (await document.Project.GetCompilationAsync())!;
        compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        var diagnostics = await compilation.WithAnalyzers([new NotSupportedQueryAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        return diagnostics.OrderBy(d => d.Location.SourceSpan.Start).ToArray();
    }

    [Fact]
    public async Task ScalarArithmeticUsesTheSameTranslationBoundaryForQueriesAndFields()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            _ = query.Where(row => row.Duration > TimeSpan.Zero && row.Discount > 0.5f);
            sorting.Field(row => row.Next);
            _ = query.OrderBy(row => row.Scaled);
            filters.Field(row => row.Scaled);
            _ = query.Where(row => row.Truncated > 1);
            sorting.Field(row => row.Unwrapped);
            _ = query.OrderBy(row => row.Mixed);
            """, """
            public DateTimeOffset? Started { get; set; }
            public DateTimeOffset? Finished { get; set; }
            public float Price { get; set; }
            public int? Optional { get; set; }
            public TimeSpan? Duration => Finished - Started;
            public DateTimeOffset? Next => Finished + Duration;
            public float Discount => Price * 0.5f;
            public TimeSpan? Scaled => Duration * 1.5;
            public int Truncated => (byte)Number;
            public int Unwrapped => (int)Optional;
            public TimeSpan? Mixed => Started - Created;
            """);
        var warnings = await Analyze(document);
        var text = await document.GetTextAsync();
        warnings.Select(d => text.ToString(d.Location.SourceSpan))
            .ShouldBe(["Scaled", "Scaled", "Truncated", "Unwrapped", "Mixed"]);
        warnings.ShouldAllBe(d => d.Id == "GEEX012");
        warnings[1].GetMessage().ShouldContain("PostFilterField");
    }

    [Fact]
    public async Task ExistingRulesFollowProviderOperationsAcrossAliasesAndOverloads()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            var source = query.Where(x => x.Ready);
            var next = source.OrderBy(x => x.Number);
            _ = next.ThenByDescending(x => x.Created.Ticks);
            _ = Queryable.Where(source, x => x.Created.Kind == DateTimeKind.Local);
            _ = source.WhereIf(enabled, x => x.Number.GetHashCode() > 0);
            _ = source.AsQueryable().Where(x => x.Created.Kind == DateTimeKind.Utc);
            """);
        (await Analyze(document)).Select(d => d.Id).ShouldBe(["GEEX004", "GEEX005", "GEEX003", "GEEX005"]);
    }

    [Fact]
    public async Task ExistingRulesExcludeInMemorySourcesAndCapturedValues()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            var list = query.ToList();
            var local = list.AsQueryable().Where(x => x.Ready);
            _ = local.OrderBy(x => x.Created.Ticks);
            _ = query.ToArray().AsQueryable().Where(x => x.Created.Kind == DateTimeKind.Local);
            _ = new List<Row>().AsQueryable().Select(x => x.Number.ToString());
            _ = query.AsEnumerable().WhereIf(enabled, x => x.Number.GetHashCode() > 0);
            _ = query.Where(x => x.Number == captured.Number.GetHashCode());
            _ = query.Where(x => list.Any(other => other.Number.GetHashCode() == x.Number));
            """);
        (await Analyze(document)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ReportsGetterChainAndAdviceAtEachDatabaseUse()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            var rows = query.WhereIf(enabled, row => row.Nested);
            _ = rows.Where(row => !row.Local);
            _ = rows.Any(row => row.Local);
            _ = rows.All(row => row.Local);
            _ = rows.Count(row => row.Local);
            _ = rows.FirstOrDefault(row => row.Local);
            _ = rows.OrderBy(row => row.Local).ThenByDescending(row => row.Nested);
            _ = rows.OrderByDescending(row => row.Nested).ThenBy(row => row.Local);
            _ = rows.Select(row => new { row.Local, row.Ready });
            _ = from row in rows where row.Local orderby row.Nested select row;
            """);
        var warnings = await Analyze(document);
        warnings.Length.ShouldBe(13);
        var text = await document.GetTextAsync();
        foreach (var warning in warnings)
        {
            warning.Id.ShouldBe("GEEX012");
            warning.Severity.ShouldBe(DiagnosticSeverity.Warning);
            var name = text.ToString(warning.Location.SourceSpan);
            name.ShouldBeOneOf("Local", "Nested");
            var message = warning.GetMessage();
            if (name == "Nested") message.ShouldContain("Nested -> Local");
            message.ShouldContain("Check");
            message.ShouldNotContain("PostFilterField");
        }
        warnings[0].GetMessage().ShouldContain("筛选");
        warnings[6].GetMessage().ShouldContain("排序");
        warnings[10].GetMessage().ShouldContain("投影");
    }

    [Fact]
    public async Task DoesNotWarnOnStoredGettersInMemoryOrUnrelatedUses()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            var map = new BsonClassMap<Row>();
            map.MapProperty(row => row.Stored);
            _ = query.Where(row => row.Ready && row.FromStored && row.Saved);
            _ = query.OrderBy(row => row.Number).ThenBy(row => row.Ready);
            _ = query.Where(row => captured.Local && row.Ready);
            _ = captured.Local;
            var local = query.ToList().AsQueryable();
            _ = local.Where(row => row.Local).OrderBy(row => row.Nested);
            _ = query.ToArray().AsQueryable().Any(row => row.Local);
            _ = query.AsEnumerable().Where(row => row.Local).OrderBy(row => row.Local);
            _ = new List<Row>().AsQueryable().Where(row => row.Nested);
            _ = (enabled ? query : local).OrderBy(row => row.Nested);
            _ = query.Where(row => local.Any(other => other.Local && other.Number == row.Number));
            filters.Field(row => row.Ready);
            filters.PostFilterField(row => row.Local);
            filters.Field(row => row.Local).Ignore();
            sorting.Field(row => row.Ready);
            IObjectTypeDescriptor<Row> output = null;
            output.Field(row => row.Local);
            """, """
            [BsonElement("stored")] public bool Saved => Check();
            public bool Stored => Check();
            public bool FromStored => Stored && Ready;
            """);
        (await Analyze(document)).ShouldBeEmpty();
    }

    [Fact]
    public async Task DistinguishesGraphQLFilteringAndSortingFromOrdinaryFields()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            filters.Field(x => x.Local).Name("editable");
            sorting.Field(x => x.Nested);
            filters.Field(x => x.Multiple);
            _ = query.Any(row => row.Recursive);
            """, """
            public bool Multiple { get { var number = Number; return number > 1; } }
            public bool Recursive => Cycle;
            public bool Cycle => Recursive;
            """);
        var warnings = await Analyze(document);
        warnings.Select(d => d.Id).ShouldBe(["GEEX012", "GEEX012", "GEEX012", "GEEX012"]);
        warnings[0].GetMessage().ShouldContain("PostFilterField");
        warnings[1].GetMessage().ShouldContain("排序");
        warnings[1].GetMessage().ShouldNotContain("PostFilterField");
        warnings[2].GetMessage().ShouldContain("单个返回表达式");
        warnings[3].GetMessage().ShouldContain("Recursive -> Cycle -> Recursive");
    }

    [Fact]
    public async Task ResolvesOnlyUnambiguousMappedInterfacesAndSupportsPartialDeclarations()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            var map = new BsonClassMap<Row>();
            map.Inherit<IView>();
            IFilterInputTypeDescriptor<IView> view = null;
            view.Field(row => row.Local);
            IFilterInputTypeDescriptor<IUnknown> other = null;
            other.Field(row => row.Local);
            """);
        var project = document.Project.AddDocument("Model.cs", """
            using MongoDB.Entities;
            public interface IView : IEntityBase { bool Local { get; } }
            public interface IUnknown : IEntityBase { bool Local { get; } }
            public sealed partial class Row : IView { }
            """).Project;
        var warnings = await Analyze(project.GetDocument(document.Id)!);
        warnings.Single().GetMessage().ShouldContain("PostFilterField");
    }

    private static async Task<CodeAction[]> Actions(Document document, Diagnostic diagnostic)
    {
        var actions = new List<CodeAction>();
        var providers = typeof(NotSupportedQueryAnalyzer).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(CodeFixProvider).IsAssignableFrom(t))
            .Select(t => (CodeFixProvider)Activator.CreateInstance(t)!);
        foreach (var provider in providers.Where(p => p.FixableDiagnosticIds.Contains(diagnostic.Id)))
            await provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic,
                (action, _) => actions.Add(action), default));
        return actions.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CodeFixRebindsTheActualFilterAndKeepsTheRestOfTheChain(bool imported)
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            filters.Field(x => x.Ready);
            filters./* keep */Field(x => x.Local).Name("editable"); // alias
            filters.Field(x => x.Nested);
            """);
        if (!imported)
        {
            var text = (await document.GetTextAsync()).ToString().Replace("using HotChocolate.Types;", "");
            document = document.WithText(SourceText.From(text));
        }

        var diagnostics = await Analyze(document);
        diagnostics.Length.ShouldBe(2);
        var action = (await Actions(document, diagnostics[0])).Single();
        action.Title.ShouldContain("PostFilterField");
        var operations = await action.GetOperationsAsync(default);
        var updated = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(document.Id)!;
        var changed = (await updated.GetTextAsync()).ToString();
        changed.ShouldContain("filters./* keep */PostFilterField(x => x.Local).Name(\"editable\"); // alias");
        changed.ShouldContain("filters.Field(x => x.Ready);");
        changed.ShouldContain("filters.Field(x => x.Nested);");
        (await Analyze(updated)).Single().GetMessage().ShouldContain("Nested -> Local");
    }

    [Fact]
    public async Task CodeFixNeverMaterializesAQueryOrChangesSortingOrRecursiveGetters()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            _ = query.Where(x => x.Local).OrderBy(x => x.Nested).Select(x => x.Local);
            sorting.Field(x => x.Local);
            filters.Field(x => x.Recursive);
            """, "public bool Recursive => Recursive;");
        var warnings = await Analyze(document);
        warnings.Length.ShouldBe(5);
        foreach (var warning in warnings)
            (await Actions(document, warning)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ReusedExpressionsAreCheckedOnlyAtProviderUses()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            System.Linq.Expressions.Expression<Func<Row, bool>> test = item => item.Local;
            var alias = test;
            _ = query.Where(alias);
            _ = query.ToList().AsQueryable().Where(test);
            _ = query.OrderBy(test);
            _ = test.Compile()(captured);
            _ = query.AsEnumerable().AsQueryable().Any(x => x.Local);
            _ = query.AsEnumerable().Where(x => x.Ready).AsQueryable().Any(x => x.Local);
            """);
        var diagnostics = await Analyze(document);
        var text = await document.GetTextAsync();
        diagnostics.Select(d => text.ToString(d.Location.SourceSpan)).ShouldBe(["alias", "test", "Local"]);
        diagnostics[0].GetMessage().ShouldContain("筛选");
        diagnostics[1].GetMessage().ShouldContain("排序");
    }

    [Fact]
    public async Task SourceAssignmentsRespectLocalAndMixedBranches()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            var source = query;
            if (enabled) source = source.Where(row => row.Ready);
            _ = source.Where(row => row.Local);
            source = source.ToList().AsQueryable();
            _ = source.Where(row => row.Local);
            source = query.OrderBy(row => row.Ready);
            _ = source.Any(row => row.Nested);
            if (enabled) source = source.ToArray().AsQueryable();
            _ = source.Where(row => row.Local);
            query = query.ToList().AsQueryable();
            _ = query.Where(row => row.Local);
            """);
        var warnings = await Analyze(document);
        var text = await document.GetTextAsync();
        warnings.Select(w => text.ToString(w.Location.SourceSpan)).ShouldBe(["Local", "Nested"]);
    }

    [Fact]
    public async Task AmbiguousMappingsAndUnrelatedMethodsAreNotProviderQueries()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            new BsonClassMap<Row>().Inherit<IView>();
            new BsonClassMap<Other>().Inherit<IView>();
            IFilterInputTypeDescriptor<IView> view = null;
            view.Field(x => x.Local);
            new Fake().Where(x => x.Local && x.Number.ToString() == "0");
            new Fake().Field(x => x.Local);
            """);
        var project = document.Project.AddDocument("Other.cs", """
            using MongoDB.Entities;
            public interface IView : IEntityBase { bool Local { get; } }
            public sealed partial class Row : IView { }
            public sealed class Other : EntityBase<Other>, IView { public bool Local => true; }
            public class Fake
            {
                public void Where(System.Func<Row,bool> predicate) { }
                public void Field(System.Func<Row,bool> predicate) { }
            }
            """).Project;
        (await Analyze(project.GetDocument(document.Id)!)).ShouldBeEmpty();
    }

    [Fact]
    public async Task CodeFixDoesNotOfferAnExplicitlyConvertedSelector()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, "filters.Field(row => (object)row.Local);");
        var diagnostic = (await Analyze(document)).Single();
        (await Actions(document, diagnostic)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ConsumerFixtureUsesRealUnitOfWorkAndHotChocolateSymbols()
    {
        using var workspace = new AdhocWorkspace();
        var source = await ProjectBasedAnalyzerVerifier<NotSupportedQueryAnalyzer>
            .GetSourceCodeForTestAsync("QueryTests/ComputedPropertyQueries.cs");
        var document = Fixture(workspace, "").WithText(SourceText.From(source));
        var diagnostics = await Analyze(document);
        diagnostics.Select(d => d.Id).ShouldBe(["GEEX012", "GEEX012", "GEEX012", "GEEX012"]);
        diagnostics.Select(d => d.GetMessage().Contains("PostFilterField")).ShouldBe([false, false, true, false]);
        diagnostics[0].GetMessage().ShouldContain("CanDispatch -> Allowed");
        diagnostics[1].GetMessage().ShouldContain("排序");
        (await Actions(document, diagnostics[2])).Length.ShouldBe(1);
    }

    [Fact]
    public async Task ExplicitStorageAndRegionsPreserveTheActualGeneratorBoundary()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            _ = query.Where(x => x.Visible);
            _ = query.Select(x => x.CalendarDay);
            _ = query.Select(x => x.MappedDay);
            """, """
            #region Business rules
            public bool Visible => Ready && Local;
            #endregion
            public DateOnly CalendarDay => DateOnly.FromDateTime(Created);
            [BsonElement("day")] public DateOnly MappedDay => CalendarDay;
            """);
        var diagnostics = await Analyze(document);
        var text = await document.GetTextAsync();
        diagnostics.Select(d => text.ToString(d.Location.SourceSpan)).ShouldBe(["Visible", "CalendarDay"]);
        diagnostics[0].GetMessage().ShouldContain("Visible -> Local");
        diagnostics[1].GetMessage().ShouldContain("DateOnly");
    }

    [Fact]
    public async Task QueryMembersFollowTheirSourceThroughGettersAndInitializers()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            _ = captured.AllRows.Where(row => row.Local);
            _ = captured.AllRows.OrderBy(row => row.Created.Ticks);
            _ = captured.Cached.Where(row => row.Local);
            _ = captured.CycleA.Select(row => row.Local);
            _ = Cache.Rows.Where(row => row.Local);
            _ = Cache.Items.Where(row => row.Created.Kind == DateTimeKind.Local);
            """, """
            private IQueryable<Row> Visible => DbContext.Query<Row>().Where(x => x.Number > 0);
            public IQueryable<Row> AllRows { get { return Visible; } }
            public IQueryable<Row> Cached => Visible.ToList().AsQueryable();
            public IQueryable<Row> CycleA => CycleB;
            public IQueryable<Row> CycleB => CycleA;
            """);
        var project = document.Project.AddDocument("Cache.cs", """
            using System.Linq;
            public static class Cache
            {
                public static readonly IQueryable<Row> Rows = new Row[0].AsQueryable();
                public static IQueryable<Row> Items { get; } = Rows;
            }
            """).Project;
        var warnings = await Analyze(project.GetDocument(document.Id)!);
        warnings.Select(w => w.Id).ShouldBe(["GEEX012", "GEEX004"]);
        var text = await document.GetTextAsync();
        foreach (var warning in warnings)
            text.Lines.GetLineFromPosition(warning.Location.SourceSpan.Start).ToString().ShouldContain("captured.AllRows");
    }

    [Fact]
    public async Task GeexQueryExtensionsPreserveSourceAndOnlyTranslateDatabaseSelectors()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            _ = query.SelectList(x => x.Local);
            _ = query.BatchLoad(x => x.Children).Where(x => x.Nested);
            var local = query.SelectList(x => x).AsQueryable().AsNoTracking();
            _ = local.Where(x => x.Local && x.Created.Kind == DateTimeKind.Local);
            _ = local.SelectList(x => x.Local);
            _ = query.ToList().AsQueryable().FilterDefaults().OrderBy(x => x.Local);
            _ = query.AsNoTracking().SelectList(x => x.Number.ToString());
            """, "public IQueryable<Row> Children => LazyQuery(() => Children);");
        var diagnostics = await Analyze(document);
        diagnostics.Select(d => d.Id).ShouldBe(["GEEX012", "GEEX012", "GEEX003"]);
        diagnostics[0].GetMessage().ShouldContain("投影");
        diagnostics[1].GetMessage().ShouldContain("Nested -> Local");
    }

    [Fact]
    public async Task BatchLoadedNavigationDoesNotImplyADatabaseQuery()
    {
        using var workspace = new AdhocWorkspace();
        var document = Fixture(workspace, """
            var parents = query.ToList();
            _ = parents.Select(x => x.Children.Select(child => child.Parent.Value.Number).ToArray());
            _ = captured.Children.Where(child => child.Local);
            _ = query.Where(row => row.HasParent);
            """, """
            public Lazy<Row> Parent => LazyQuery(() => Parent);
            public IQueryable<Row> Children => LazyQuery(() => Children);
            public bool HasParent => Parent.Value != null;
            """);
        var diagnostics = await Analyze(document);
        diagnostics.Select(d => d.Id).ShouldBe(["GEEX012"]);
        diagnostics.Single().GetMessage().ShouldContain("HasParent");
    }
}
