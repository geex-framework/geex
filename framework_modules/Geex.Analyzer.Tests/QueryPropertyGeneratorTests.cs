using System;
using System.IO;
using System.Linq;
using Geex.Analyzer.SourceGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Shouldly;
using Xunit;

namespace Geex.Analyzer.Tests;

public class QueryPropertyGeneratorTests
{
    [Fact]
    public void EmitsOnlyAccessibleScalarGettersAndPreservesBinding()
    {
        const string source = """
            using MongoDB.Entities;
            using Mode = Domain.State;

            namespace Domain
            {
                public enum State { Default, Submitted }
                public sealed class Item : EntityBase<Item>
                {
                    public Mode State { get; set; }
                    public int Count { get; set; }
                    public int? Limit { get; set; }
                    public string @class { get; set; }
                    public string Name => this.@class;
                    public const int DefaultLimit = 10;
                    internal int Maximum { get => (Limit ?? DefaultLimit); }
                    #region Business rules
                    public bool Ready { get { return State == Mode.Default && Count < Maximum; } }
                    #endregion
                    public int Allowed => Ready ? Maximum - Count : 0;
                    public System.DateTimeOffset? Start { get; set; }
                    public System.DateTimeOffset? End { get; set; }
                    public System.TimeSpan? Duration => End - Start;
                    public System.TimeSpan? Scaled => Duration * 1.5;
                    public int Truncated => (byte)Count;
                    public int Unwrapped => (int)Limit;
                    public float Price { get; set; }
                    public float Discount => Price * 0.5f;
                    public int this[int i] => Count + i;
                    public int Index => this[0];
                    private int Secret => Count;
                    public int Hidden => Secret;
                    public string Label => Name.ToUpper();
                    public int Mutable { get => Count; set => Count = value; }
                }
            }

            namespace Other
            {
                public sealed class Item : EntityBase<Item> { public int Answer => 42; }
                public sealed class Dto { public bool Enabled => true; }
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("QueryPropertyFixture", [CSharpSyntaxTree.ParseText(source)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(new QueryPropertyGenerator());
        var result = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _).GetRunResult();
        result.Diagnostics.ShouldBeEmpty();
        updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        var generated = result.GeneratedTrees.Single().ToString();
        generated.ShouldContain("global::Domain.State.@Default");
        generated.ShouldContain("global::Domain.Item.@DefaultLimit");
        generated.ShouldContain("row.@class");
        generated.ShouldContain("global::Other.Item");
        foreach (var property in new[] { "Name", "Maximum", "Ready", "Allowed", "Answer", "Duration", "Discount" })
            generated.ShouldContain($"row => row.@{property},");
        generated.Split(".Register<").Length.ShouldBe(8);
    }
}
