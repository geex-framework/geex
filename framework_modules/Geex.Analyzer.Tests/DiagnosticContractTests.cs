using System.Linq;
using Geex.Analyzer.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Geex.Analyzer.Tests;

public class DiagnosticContractTests
{
    [Fact]
    public void DiagnosticIdsAreUniqueAndConventionsAreAdvisory()
    {
        var descriptors = typeof(BannedMediatRAnalyzer).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(type))
            .SelectMany(type => ((DiagnosticAnalyzer)System.Activator.CreateInstance(type)!).SupportedDiagnostics)
            .ToArray();
        Assert.Equal(descriptors.Length, descriptors.Select(d => d.Id).Distinct().Count());
        Assert.All(new BannedMediatRAnalyzer().SupportedDiagnostics,
            d => Assert.Equal(DiagnosticSeverity.Info, d.DefaultSeverity));
    }
}
