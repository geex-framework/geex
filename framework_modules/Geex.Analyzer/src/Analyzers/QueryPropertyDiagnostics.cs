#nullable enable

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Geex.Analyzer.Analyzers;

internal sealed class QueryPropertyDiagnostics(Compilation compilation)
{
    internal const string Id = "GEEX012";
    internal const string Fixable = "DirectFilter";
    internal static readonly DiagnosticDescriptor Rule = new(Id, "计算属性无法用于数据库查询",
        "计算属性 '{0}' 无法由 Geex 展开, {1}. {2}.", "Query", DiagnosticSeverity.Warning, true);

    private readonly INamedTypeSymbol? _filter = compilation.GetTypeByMetadataName(
        "HotChocolate.Data.Filters.IFilterInputTypeDescriptor`1");
    private readonly INamedTypeSymbol? _sort = compilation.GetTypeByMetadataName(
        "HotChocolate.Data.Sorting.ISortInputTypeDescriptor`1");
    private readonly ConcurrentDictionary<IPropertySymbol, QueryPropertyTranslation?> _translations =
        new(SymbolEqualityComparer.Default);
    private QueryPropertyMappings? _mappings;
    private bool _mappingReady;
    private object? _mappingLock;

    public void CheckField(OperationAnalysisContext context, IInvocationOperation call, QueryExecution execution)
    {
        var type = call.TargetMethod.ContainingType.OriginalDefinition;
        var filter = SymbolEqualityComparer.Default.Equals(type, _filter);
        if (!filter && !SymbolEqualityComparer.Default.Equals(type, _sort)) return;
        if (call.Arguments.Length != 1 ||
            execution.Selector(call.Arguments[0], context.CancellationToken) is not { } lambda ||
            QueryExecution.DirectProperty(lambda) is not { } property) return;
        for (var parent = call.Parent as IInvocationOperation; parent != null; parent = parent.Parent as IInvocationOperation)
        {
            if (parent.TargetMethod.Name == "Ignore" &&
                (parent.Arguments.IsEmpty || parent.Arguments[0].Value.ConstantValue is { HasValue: true, Value: true }))
                return;
        }
        var selector = call.Arguments[0].Value;
        Check(context, property, filter ? "FilterField" : "OrderBy",
            QueryExecution.Unwrap(selector) == lambda ? null : selector.Syntax.GetLocation());
    }

    public void Check(OperationAnalysisContext context, IPropertyReferenceOperation access, string operation, Location? use)
    {
        if (access.Property.SetMethod != null || access.Property.IsStatic || access.Property.IsIndexer) return;
        var path = new List<IPropertySymbol>();
        var visited = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        var recursive = false;
        var reason = FindFailure(access.Property);
        if (reason == null) return;

        var advice = operation switch
        {
            _ when recursive => "请先消除 getter 的循环依赖",
            "FilterField" => "若候选范围可控且属性可在本地求值, 可用 PostFilterField 显式后置筛选",
            "OrderBy" or "OrderByDescending" or "ThenBy" or "ThenByDescending" =>
                "请使用可翻译的排序键, 或在限定范围后对完整候选集进行内存排序",
            "Select" or "SelectMany" or "SelectList" => "请先投影所需的存储字段, 在物化后计算该值",
            _ => "请改写为可翻译的查询条件, 或在限定候选范围后进行内存筛选"
        };
        var location = use ?? (access.Syntax is MemberAccessExpressionSyntax member
            ? member.Name.GetLocation() : access.Syntax.GetLocation());
        var properties = use == null && operation == "FilterField" && !recursive
            ? ImmutableDictionary<string, string?>.Empty.Add(Fixable, "true") : null;
        context.ReportDiagnostic(Diagnostic.Create(Rule, location, properties,
            string.Join(" -> ", path.Select(p => p.Name)), reason, advice));

        string? FindFailure(IPropertySymbol property)
        {
            if (property.SetMethod != null) return null;
            var cancellation = context.CancellationToken;
            cancellation.ThrowIfCancellationRequested();
            var mappings = LazyInitializer.EnsureInitialized(ref _mappings, ref _mappingReady, ref _mappingLock,
                () => new QueryPropertyMappings(compilation, cancellation));
            var resolved = mappings!.Resolve(property);
            if (resolved == null) return null;
            if (!visited.Add(resolved))
            {
                if (!path.Contains(resolved, SymbolEqualityComparer.Default)) return null;
                recursive = true;
                path.Add(resolved);
                return "检测到循环依赖";
            }

            var translation = _translations.GetOrAdd(resolved, symbol =>
            {
                if (symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellation)
                    is not PropertyDeclarationSyntax declaration) return null;
                return QueryPropertyTranslation.Analyze(symbol, declaration,
                    compilation.GetSemanticModel(declaration.SyntaxTree), cancellation);
            });
            if (translation == null) return null;
            path.Add(resolved);
            if (translation.Reason != null) return translation.Reason;
            foreach (var dependency in translation.Dependencies)
                if (FindFailure(dependency) is { } failure) return failure;
            path.RemoveAt(path.Count - 1);
            return null;
        }
    }
}
