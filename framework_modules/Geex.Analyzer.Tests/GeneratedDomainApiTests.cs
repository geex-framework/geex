using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Geex.Analyzer.SourceGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Geex.Analyzer.Tests;

public class GeneratedDomainApiTests
{
    [Fact]
    public void SameNamedEntitiesAndEnumDefaultsCompileForBothConsumers()
    {
        const string source = """
            using Geex;
            using Geex.Storage;
            namespace Cart {
                public enum Mode : long { Normal = -1 }
                public sealed class Entry : Entity<Entry> {
                    public Entry(Mode mode = Mode.Normal, IUnitOfWork work = null) {}
                }
                public static class Submit { public static Entry Add(IUnitOfWork work) => work.Create(); }
            }
            namespace Stock {
                public sealed class Entry : Entity<Entry> {
                    public Entry(string sku, IUnitOfWork work) {}
                }
                public static class Submit { public static Entry Add(IUnitOfWork work) => work.Create("sku"); }
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("TwoModules", [CSharpSyntaxTree.ParseText(source)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(new IUnitOfWorkCreateMethodGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var output = new MemoryStream();
        var result = updated.Emit(output);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var create = Assembly.Load(output.ToArray()).GetType("Cart.IUnitOfWorkExtensions_Entry")!.GetMethod("Create")!;
        Assert.Equal(-1L, create.GetParameters().Last().RawDefaultValue);
    }

    [Fact]
    public void ConsumerCanCreateAnEntityWithThePublishedEnumerationValueAsItsDefault()
    {
        const string source = """
            using Geex;
            using Geex.Storage;

            namespace HelpDesk;

            public sealed class TicketKind : Enumeration<TicketKind>
            {
                private const string AccessCode = "access-request";
                public static TicketKind Access { get; } = FromNameAndValue(nameof(Access), AccessCode);
            }

            public sealed record OpenTicket(string Kind);

            public sealed partial class Ticket : Entity<Ticket>
            {
                public Ticket(OpenTicket input, IUnitOfWork work) => Kind = input.Kind;
            }

            public sealed partial class Ticket
            {
                public string Kind { get; }
            }

            public static class Inbox
            {
                public static Ticket Submit(IUnitOfWork work, string kind = Enumerations.TicketKind.Access)
                    => work.Create(new OpenTicket(kind));
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("HelpDesk", [CSharpSyntaxTree.ParseText(source)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(new EnumerationConstantsGenerator(), new IUnitOfWorkCreateMethodGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);
        Assert.Empty(diagnostics);

        using var output = new MemoryStream();
        var result = updated.Emit(output);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var inbox = Assembly.Load(output.ToArray()).GetType("HelpDesk.Inbox", throwOnError: true)!;
        var kind = inbox.GetMethod("Submit")!.GetParameters().Single(p => p.Name == "kind");
        Assert.Equal("access-request", kind.DefaultValue);
    }
}
