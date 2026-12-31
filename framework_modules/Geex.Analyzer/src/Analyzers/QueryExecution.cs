#nullable enable

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Geex.Analyzer.Analyzers;

/// <summary>Determine which LINQ operators still build a provider expression, including static calls.</summary>
internal sealed class QueryExecution(Compilation compilation)
{
    private readonly ConcurrentDictionary<SyntaxNode, bool> _sources = new();
    private readonly INamedTypeSymbol? _queryable = compilation.GetTypeByMetadataName("System.Linq.Queryable");
    private readonly INamedTypeSymbol? _enumerable = compilation.GetTypeByMetadataName("System.Linq.Enumerable");
    private readonly INamedTypeSymbol? _contract = compilation.GetTypeByMetadataName("System.Linq.IQueryable`1");
    private readonly INamedTypeSymbol? _expression = compilation.GetTypeByMetadataName("System.Linq.Expressions.Expression`1");
    private readonly INamedTypeSymbol? _local = compilation.GetTypeByMetadataName("System.Linq.EnumerableQuery`1");
    private readonly INamedTypeSymbol? _whereIf = compilation.GetTypeByMetadataName("System.Linq.AbpQueryableExtensions");
    private readonly INamedTypeSymbol? _linq = compilation.GetTypeByMetadataName("MongoDB.Entities.IEntityBase")
        ?.ContainingAssembly.GetTypeByMetadataName("System.Linq.LinqExtensions");
    private readonly INamedTypeSymbol? _entity = compilation.GetTypeByMetadataName("MongoDB.Entities.IEntityBase");
    private readonly INamedTypeSymbol? _entityBase = compilation.GetTypeByMetadataName("MongoDB.Entities.EntityBase`1");

    public bool IsEntity(ITypeSymbol? type) => type != null && _entity != null &&
        (Same(type, _entity) || type.AllInterfaces.Contains(_entity, SymbolEqualityComparer.Default));

    public bool IsProviderCall(IInvocationOperation call, CancellationToken cancellation) =>
        IsOperator(call.TargetMethod) && Source(call) is { } source && IsProvider(source, cancellation);

    private bool IsOperator(IMethodSymbol method) =>
        Same(method.ContainingType, _queryable) ||
        (method.Name == "WhereIf" && Same(method.ContainingType, _whereIf)) ||
        (method.Name == "SelectList" && Same(method.ContainingType, _linq));

    // Query wrappers such as AsNoTracking and BatchLoad preserve the source. Their navigation
    // selectors do not become database projections. SelectList, on the other hand, ends the query.
    private bool PreservesSource(IMethodSymbol method) =>
        Same(method.ContainingType, _queryable) ||
        (method.IsExtensionMethod && QueryType(method.ReturnType) &&
            method.Parameters.Length > 0 && QueryType(method.Parameters[0].Type));

    private static IOperation? Source(IInvocationOperation call) =>
        call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value;

    internal static IPropertyReferenceOperation? DirectProperty(IAnonymousFunctionOperation lambda)
    {
        if (lambda.Body.Operations.Length == 1 && lambda.Body.Operations[0] is IReturnOperation { ReturnedValue: { } value } &&
            Unwrap(value) is IPropertyReferenceOperation { Instance: IParameterReferenceOperation receiver } property &&
            lambda.Symbol.Parameters.Length == 1 && Same(receiver.Parameter, lambda.Symbol.Parameters[0]))
            return property;
        return null;
    }

    internal static IOperation Unwrap(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IConversionOperation { OperatorMethod: null } conversion: operation = conversion.Operand; break;
                case IParenthesizedOperation parentheses: operation = parentheses.Operand; break;
                case IDelegateCreationOperation creation: operation = creation.Target; break;
                default: return operation;
            }
        }
    }

    private bool IsProvider(IOperation operation, CancellationToken cancellation, ImmutableHashSet<ISymbol>? members = null)
    {
        bool From(IOperation value) => IsProvider(value, cancellation, members);

        cancellation.ThrowIfCancellationRequested();
        operation = Unwrap(operation);
        switch (operation)
        {
            case IInvocationOperation call when PreservesSource(call.TargetMethod):
                return Source(call) is { } input && From(input);
            case IInvocationOperation call when Same(call.TargetMethod.ContainingType, _enumerable):
                // AsEnumerable alone is an identity conversion. AsQueryable can recover the original provider.
                return call.TargetMethod.Name == "AsEnumerable" && Source(call) is { } items && From(items);
            case IInvocationOperation { TargetMethod: { Name: "LazyQuery" } method }
                when Same(method.ContainingType.OriginalDefinition, _entityBase):
                // LazyQuery can read an in-memory BatchLoad result while retaining the same IQueryable type.
                return false;
            case IConditionalOperation conditional:
                return conditional.WhenFalse != null && From(conditional.WhenTrue) && From(conditional.WhenFalse);
            case ICoalesceOperation coalesce:
                return From(coalesce.Value) && From(coalesce.WhenNull);
            case IMemberReferenceOperation member when QueryType(member.Type):
                var symbol = member.Member.OriginalDefinition;
                if (members?.Contains(symbol) == true) return false;
                return _sources.GetOrAdd(member.Syntax, _ =>
                {
                    var expression = symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellation) switch
                    {
                        PropertyDeclarationSyntax property => QueryPropertyTranslation.GetterExpression(property)
                            ?? property.Initializer?.Value,
                        VariableDeclaratorSyntax field => field.Initializer?.Value,
                        _ => null
                    };
                    if (expression == null) return !IsEntity(member.Instance?.Type);
                    var value = compilation.GetSemanticModel(expression.SyntaxTree).GetOperation(expression, cancellation);
                    var path = members ?? ImmutableHashSet.Create<ISymbol>(SymbolEqualityComparer.Default);
                    return value != null && IsProvider(value, cancellation, path.Add(symbol));
                });
            case ILocalReferenceOperation local:
                return _sources.GetOrAdd(local.Syntax, _ => IsProviderVariable(local, local.Local, cancellation, members));
            case IParameterReferenceOperation parameter:
                return _sources.GetOrAdd(parameter.Syntax, _ =>
                    IsProviderVariable(parameter, parameter.Parameter, cancellation, members));
            default:
                return QueryType(operation.Type);
        }
    }

    private bool QueryType(ITypeSymbol? type) =>
        type != null && _contract != null && !Same(type.OriginalDefinition, _local) &&
        (Same(type.OriginalDefinition, _contract) || type.AllInterfaces.Any(i => Same(i.OriginalDefinition, _contract)));

    public IAnonymousFunctionOperation? Selector(IArgumentOperation argument, CancellationToken cancellation)
    {
        if (!Same(argument.Parameter?.Type.OriginalDefinition, _expression)) return null;
        var value = Unwrap(argument.Value);
        while (value is ILocalReferenceOperation local)
        {
            var candidates = Values(local, local.Local, cancellation).Take(2).ToArray();
            if (candidates.Length != 1 || candidates[0] == null) return null;
            value = Unwrap(candidates[0]!);
        }
        return value as IAnonymousFunctionOperation;
    }

    private bool IsProviderVariable(IOperation use, ISymbol symbol, CancellationToken cancellation,
        ImmutableHashSet<ISymbol>? members)
    {
        // A branch joining local and provider sources is inconclusive. An IQueryable parameter is
        // the query contract at the method boundary until it is assigned a different source.
        foreach (var value in Values(use, symbol, cancellation))
        {
            if (value == null) return symbol is IParameterSymbol && QueryType(use.Type);
            if (!IsProvider(value, cancellation, members)) return false;
        }
        return true;
    }

    private IEnumerable<IOperation?> Values(IOperation use, ISymbol symbol, CancellationToken cancellation)
    {
        var declaration = symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellation);
        var position = use.Syntax.SpanStart;
        if (declaration == null || declaration.SyntaxTree != use.Syntax.SyntaxTree ||
            position <= declaration.SpanStart)
        {
            yield return null;
            yield break;
        }
        var model = use.SemanticModel ?? compilation.GetSemanticModel(declaration.SyntaxTree);
        var scope = declaration is ParameterSyntax ? declaration.Parent?.Parent : declaration.FirstAncestorOrSelf<BlockSyntax>();
        if (scope != null)
        {
            foreach (var assignment in scope.DescendantNodes(n => n.SpanStart < position)
                         .OfType<AssignmentExpressionSyntax>().Reverse())
            {
                if (assignment.Span.End > position || assignment.SpanStart <= declaration.SpanStart ||
                    assignment.Left is not IdentifierNameSyntax id || id.Identifier.ValueText != symbol.Name ||
                    !Same(model.GetSymbolInfo(id, cancellation).Symbol, symbol)) continue;
                yield return model.GetOperation(assignment.Right, cancellation);
                if (assignment.Parent is ExpressionStatementSyntax { Parent: BlockSyntax block } &&
                    block.Span.Contains(use.Syntax.Span)) yield break;
            }
        }
        yield return declaration is VariableDeclaratorSyntax { Initializer: { } initializer } &&
            initializer.Span.End <= position ? model.GetOperation(initializer.Value, cancellation) : null;
    }

    private static bool Same(ISymbol? left, ISymbol? right) =>
        right != null && SymbolEqualityComparer.Default.Equals(left, right);
}
