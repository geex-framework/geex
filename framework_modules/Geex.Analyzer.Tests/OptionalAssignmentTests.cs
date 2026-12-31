using System.Threading.Tasks;
using Geex.Analyzer.Analyzers;
using Geex.Analyzer.CodeFixProviders;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Geex.Analyzer.Tests;

public class OptionalAssignmentTests
{
    private const string Model = """
        using HotChocolate;
        class Edit
        {
            public Optional<string> Name { get; set; }
        }
        class Record
        {
            public string Name { get; set; }
            public void Apply(Edit request)
            {
        """;

    private static string Source(string body) => Model + "\n        " + body + "\n    }\n}\n";

    [Fact]
    public async Task MissingCheckOffersGuardThatRetainsExplicitNull()
    {
        var test = new CSharpCodeFixTest<OptionalAssignmentAnalyzer, OptionalAssignmentCodeFixProvider, GeexVerifier>
        {
            ReferenceAssemblies = ReferenceAssemblies.Net.Net100,
            TestCode = Source("{|#0:Name = request.Name.Value|}; // keep"),
            FixedCode = Source($"if (request.Name.HasValue){System.Environment.NewLine}            Name = request.Name.Value; // keep"),
        };
        test.TestState.AdditionalReferences.Add(MetadataReference.CreateFromFile(typeof(HotChocolate.Optional<>).Assembly.Location));
        test.ExpectedDiagnostics.Add(new DiagnosticResult("GEEX011", DiagnosticSeverity.Info)
            .WithLocation(0).WithArguments("request.Name"));
        await test.RunAsync();
    }

    [Theory]
    [InlineData("if (request.Name.HasValue) Name = request.Name.Value;")]
    [InlineData("if (!request.Name.HasValue) return; Name = request.Name.Value;")]
    [InlineData("if (request.Name is { HasValue: true, Value: var value }) Name = value;")]
    [InlineData("var name = new { Value = \"x\" }; Name = name.Value;")]
    [InlineData("Name = request.Name.HasValue ? request.Name.Value : Name;")]
    public async Task PreservesDeliberateMapping(string body)
    {
        var test = new CSharpAnalyzerTest<OptionalAssignmentAnalyzer, GeexVerifier>
        {
            ReferenceAssemblies = ReferenceAssemblies.Net.Net100,
            TestCode = Source(body),
        };
        test.TestState.AdditionalReferences.Add(MetadataReference.CreateFromFile(typeof(HotChocolate.Optional<>).Assembly.Location));
        await test.RunAsync();
    }
}
