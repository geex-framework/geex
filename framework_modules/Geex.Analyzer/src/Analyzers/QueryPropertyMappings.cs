#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Geex.Analyzer.Analyzers;

// Only explicit, statically visible mappings can override getter analysis. Do not guess from an interface name.
internal sealed class QueryPropertyMappings
{
    private readonly HashSet<IPropertySymbol> _stored = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ITypeSymbol, INamedTypeSymbol?> _implementations = new(SymbolEqualityComparer.Default);

    public QueryPropertyMappings(Compilation compilation, CancellationToken cancellation)
    {
        var map = compilation.GetTypeByMetadataName("MongoDB.Bson.Serialization.BsonClassMap`1");
        var extensions = compilation.GetTypeByMetadataName("MongoDB.Bson.Serialization.BsonExtensions");
        if (map == null) return;
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancellation.ThrowIfCancellationRequested();
            SemanticModel? model = null;
            foreach (var invocation in tree.GetRoot(cancellation).DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax member ||
                    member.Name.Identifier.ValueText is not ("Inherit" or "MapProperty" or "MapMember" or "MapIdMember"))
                    continue;
                model ??= compilation.GetSemanticModel(tree);
                if (model.GetOperation(invocation, cancellation) is not IInvocationOperation call) continue;
                var method = call.TargetMethod;
                if (method.Name == "Inherit" && SymbolEqualityComparer.Default.Equals(method.ContainingType, extensions) &&
                    method.TypeArguments.Length == 1 && method.TypeArguments[0] is { TypeKind: TypeKind.Interface } contract &&
                    QueryExecution.Unwrap(call.Arguments[0].Value).Type is INamedTypeSymbol receiver &&
                    SymbolEqualityComparer.Default.Equals(receiver.OriginalDefinition, map) &&
                    receiver.TypeArguments[0] is INamedTypeSymbol implementation)
                {
                    if (_implementations.TryGetValue(contract, out var prior) &&
                        !SymbolEqualityComparer.Default.Equals(prior, implementation))
                        _implementations[contract] = null;
                    else _implementations[contract] = implementation;
                }
                else if (method.ContainingType.ContainingAssembly.Equals(map.ContainingAssembly,
                             SymbolEqualityComparer.Default) && call.Arguments.Length == 1 &&
                         call.Instance?.Type is INamedTypeSymbol owner &&
                         SymbolEqualityComparer.Default.Equals(owner.OriginalDefinition, map))
                {
                    var selector = QueryExecution.Unwrap(call.Arguments[0].Value);
                    if (selector is IAnonymousFunctionOperation lambda &&
                        QueryExecution.DirectProperty(lambda) is { } property)
                        _stored.Add(property.Property);
                    else if (selector.ConstantValue is { HasValue: true, Value: string name })
                        _stored.UnionWith(owner.TypeArguments[0].GetMembers(name).OfType<IPropertySymbol>());
                }
            }
        }
    }

    public IPropertySymbol? Resolve(IPropertySymbol member)
    {
        if (member.ContainingType.TypeKind == TypeKind.Interface)
        {
            if (!_implementations.TryGetValue(member.ContainingType, out var type) ||
                type?.FindImplementationForInterfaceMember(member) is not IPropertySymbol implementation) return null;
            member = implementation;
        }

        if (_stored.Contains(member) || member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() is
                "MongoDB.Bson.Serialization.Attributes.BsonElementAttribute" or
                "MongoDB.Bson.Serialization.Attributes.BsonIdAttribute" or
                "MongoDB.Bson.Serialization.Attributes.BsonExtraElementsAttribute"))
            return null;
        return member;
    }
}
