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
    private static Assembly Compile(string name, string source, params IIncrementalGenerator[] generators)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(generators);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);
        Assert.Empty(diagnostics);
        using var output = new MemoryStream();
        var result = updated.Emit(output);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return Assembly.Load(output.ToArray());
    }

    public class Work : DispatchProxy
    {
        protected override object Invoke(MethodInfo method, object[] args) => throw new NotSupportedException(method.Name);
    }

    [Fact]
    public void CreateRequiresTheFrameworkEntityAndWorkSymbols()
    {
        const string source = """
            using Geex;
            using ActiveEntity = Geex.Storage.Entity<Orders.Entry>;
            public sealed class Draft : Geex.Storage.Entity<Draft> { public Draft(IUnitOfWork work) {} }
            public static class SubmitDraft { public static Draft Run(IUnitOfWork work) => work.Create(); }
            namespace Other
            {
                public class Entity<T> {}
                public interface IUnitOfWork {}
            }
            namespace Orders
            {
                public sealed class NonEntity : Other.Entity<NonEntity> { public NonEntity(IUnitOfWork work) {} }
                public sealed class Foreign : Geex.Storage.Entity<Foreign> { public Foreign(Other.IUnitOfWork work) {} }
                public abstract class EntryBase : ActiveEntity {}
                public sealed class Entry : EntryBase { public Entry(IUnitOfWork work) {} }
                public static class Submit { public static Entry Run(IUnitOfWork work) => work.Create(); }
            }
            """;
        var assembly = Compile("Symbols", source, new IUnitOfWorkCreateMethodGenerator());
        Assert.Null(assembly.GetType("Orders.IUnitOfWorkExtensions_NonEntity"));
        Assert.Null(assembly.GetType("Orders.IUnitOfWorkExtensions_Foreign"));
        Assert.NotNull(assembly.GetType("IUnitOfWorkExtensions_Draft"));
        Assert.NotNull(assembly.GetType("Orders.IUnitOfWorkExtensions_Entry"));
    }

    [Fact]
    public void CreateOnlyExposesPublicEntitiesConstructibleWithoutAnInitializer()
    {
        const string source = """
            using System.Diagnostics.CodeAnalysis;
            using Geex;
            using Geex.Storage;
            namespace Records;
            public abstract class Template : Entity<Template> { public Template(IUnitOfWork work) {} }
            internal sealed class Local : Entity<Local> { public Local(IUnitOfWork work) {} }
            public sealed class Draft : Entity<Draft>
            {
                public Draft(IUnitOfWork work) => Work = work;
                public IUnitOfWork Work { get; }
            }
            public sealed class Log : Entity<Log>
            {
                public required string Text { get; init; }
                public Log(IUnitOfWork work) {}
                [SetsRequiredMembers]
                public Log(string @event, IUnitOfWork work) => Text = @event;
            }
            public static class Submit
            {
                public static bool Run(IUnitOfWork work) =>
                    work.Create().Work == work && work.Create(@event: "saved").Text == "saved";
            }
            """;
        var assembly = Compile("Records", source, new IUnitOfWorkCreateMethodGenerator());
        var submit = assembly.GetType("Records.Submit")!.GetMethod("Run")!.CreateDelegate<Func<IUnitOfWork, bool>>();
        Assert.True(submit(DispatchProxy.Create<IUnitOfWork, Work>()));
    }

    [Theory]
    [InlineData("Omitted")]
    [InlineData("Overloaded")]
    public void CreateForwardsTheDeclaredArgumentsAndOriginalWork(string call)
    {
        const string source = """
            using Geex;
            using Geex.Storage;
            namespace Orders;
            public record Order;
            public record PriorityOrder : Order;
            public sealed class Entry : Entity<Entry>
            {
                public string Note { get; }
                public IUnitOfWork Work { get; }
                public Entry(Order order, string note = null, IUnitOfWork work = null) => (Note, Work) = (note, work);
                public Entry(PriorityOrder order, string note, IUnitOfWork work) => (Note, Work) = ("priority", work);
            }
            public static class Submit
            {
                public static bool Omitted(IUnitOfWork work)
                {
                    var item = work.Create(new Order());
                    return item.Note == null && item.Work == work;
                }
                public static bool Overloaded(IUnitOfWork work)
                {
                    Order input = new PriorityOrder();
                    var item = work.Create(input, "ordinary");
                    return item.Note == "ordinary" && item.Work == work;
                }
            }
            """;
        var assembly = Compile("Orders" + call, source, new IUnitOfWorkCreateMethodGenerator());
        var submit = assembly.GetType("Orders.Submit")!.GetMethod(call)!.CreateDelegate<Func<IUnitOfWork, bool>>();
        Assert.True(submit(DispatchProxy.Create<IUnitOfWork, Work>()));
    }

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
        var assembly = Compile("TwoModules", source, new IUnitOfWorkCreateMethodGenerator());
        var create = assembly.GetType("Cart.IUnitOfWorkExtensions_Entry")!.GetMethod("Create")!;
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
        var assembly = Compile("HelpDesk", source, new EnumerationConstantsGenerator(), new IUnitOfWorkCreateMethodGenerator());
        var inbox = assembly.GetType("HelpDesk.Inbox", throwOnError: true)!;
        var kind = inbox.GetMethod("Submit")!.GetParameters().Single(p => p.Name == "kind");
        Assert.Equal("access-request", kind.DefaultValue);
    }
}
