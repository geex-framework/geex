#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Geex.Analyzer.Analyzers
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class AutoBatchLoadDependsOnAnalyzer : DiagnosticAnalyzer
    {
        public const string DiagnosticId = "GEEX007";

        public static readonly DiagnosticDescriptor MissingAutoBatchLoadDependsOnRule = new DiagnosticDescriptor(
            DiagnosticId,
            "缺少 AutoBatchLoadDependsOn",
            "计算属性 '{0}' 在 getter 中访问了 Lazy 导航 '{1}'，但未声明 [AutoBatchLoadDependsOn]。",
            "GraphQL",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "当计算属性间接访问已注册的 Lazy 导航时，应声明 AutoBatchLoadDependsOn 以供 AutoBatchLoad 扩展 batch 路径。");

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(MissingAutoBatchLoadDependsOnRule);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSymbolStartAction(AnalyzeEntity, SymbolKind.NamedType);
        }

        private static void AnalyzeEntity(SymbolStartAnalysisContext context)
        {
            if (context.Symbol is not INamedTypeSymbol type || !IsEntityType(type))
                return;

            var navigations = new ConcurrentDictionary<IPropertySymbol, byte>(SymbolEqualityComparer.Default);
            var accesses = new ConcurrentDictionary<IMethodSymbol, ConcurrentDictionary<ISymbol, byte>>(SymbolEqualityComparer.Default);

            // Collect each member once. Partial classes and helper methods can span several syntax trees.
            context.RegisterOperationAction(operation =>
            {
                if (operation.ContainingSymbol is not IMethodSymbol owner ||
                    !SymbolEqualityComparer.Default.Equals(owner.ContainingType, type))
                    return;

                if (operation.Operation is IInvocationOperation call &&
                    call.TargetMethod.ContainingType.MetadataName == "EntityBase`1" &&
                    call.TargetMethod.ContainingNamespace.ToDisplayString() == "MongoDB.Entities" &&
                    call.TargetMethod.Name is "ConfigLazyQuery" or "LazyQuery")
                {
                    var selector = call.Arguments.FirstOrDefault(arg => arg.Parameter?.Ordinal == 0);
                    if (selector?.Value.DescendantsAndSelf().OfType<IPropertyReferenceOperation>().FirstOrDefault()
                        is { Property: var navigation } && IsPropertyOnTypeHierarchy(navigation, type))
                        navigations.TryAdd(navigation, 0);

                    return;
                }

                if (owner.MethodKind != MethodKind.PropertyGet && !IsExpandablePrivateMethod(owner, type))
                    return;

                for (var parent = operation.Operation.Parent; parent != null; parent = parent.Parent)
                    if (parent is INameOfOperation)
                        return;

                ISymbol? dependency = operation.Operation switch
                {
                    IPropertyReferenceOperation { Property: var property, Instance: IInstanceReferenceOperation
                        { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } }
                        when IsPropertyOnTypeHierarchy(property, type) => property,
                    IInvocationOperation { TargetMethod: var method, Instance: IInstanceReferenceOperation
                        { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } }
                        when IsExpandablePrivateMethod(method, type) => method,
                    _ => null
                };
                if (dependency != null)
                    accesses.GetOrAdd(owner, _ => new ConcurrentDictionary<ISymbol, byte>(SymbolEqualityComparer.Default))
                        .TryAdd(dependency, 0);
            }, OperationKind.Invocation, OperationKind.PropertyReference);

            context.RegisterSymbolEndAction(end =>
            {
                foreach (var entry in accesses)
                {
                    if (entry.Key.AssociatedSymbol is not IPropertySymbol
                        { IsStatic: false, DeclaredAccessibility: Accessibility.Public } property ||
                        property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(end.CancellationToken)
                            is not PropertyDeclarationSyntax declaration)
                        continue;

                    var declared = GetDeclaredDependsOnNavigationNames(property);
                    var pending = new Stack<ISymbol>(entry.Value.Keys);
                    var visited = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                    while (pending.Count != 0)
                    {
                        var dependency = pending.Pop();
                        if (!visited.Add(dependency))
                            continue;

                        var implementation = dependency switch
                        {
                            IMethodSymbol helper => helper,
                            IPropertySymbol getter when !navigations.ContainsKey(getter) => getter.GetMethod,
                            _ => null
                        };
                        if (implementation != null && accesses.TryGetValue(implementation, out var nested))
                        {
                            foreach (var target in nested.Keys)
                                pending.Push(target);
                        }

                        if (dependency is not IPropertySymbol navigation ||
                            SymbolEqualityComparer.Default.Equals(property, navigation) ||
                            declared.Contains(navigation.Name) ||
                            !(navigations.ContainsKey(navigation) || IsInheritedNavigation(navigation, type)))
                            continue;

                        end.ReportDiagnostic(Diagnostic.Create(MissingAutoBatchLoadDependsOnRule,
                            declaration.Identifier.GetLocation(), CreateProperties(navigation.Name),
                            property.Name, navigation.Name));
                    }
                }
            });
        }

        private static bool IsEntityType(INamedTypeSymbol type) =>
            type.AllInterfaces.Any(iface => iface.MetadataName == "IEntityBase" &&
                iface.ContainingNamespace.ToDisplayString() == "MongoDB.Entities");

        // Base registrations may be in a referenced assembly with no source available.
        private static bool IsInheritedNavigation(IPropertySymbol property, INamedTypeSymbol type) =>
            !SymbolEqualityComparer.Default.Equals(property.ContainingType, type) &&
            property.Type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named &&
            (named.OriginalDefinition.MetadataName, named.ContainingNamespace.ToDisplayString()) is
                ("IQueryable`1", "System.Linq") or ("Lazy`1" or "ResettableLazy`1", "System") &&
            named.TypeArguments[0] is INamedTypeSymbol element && IsEntityType(element);

        private static bool IsExpandablePrivateMethod(IMethodSymbol method, INamedTypeSymbol containingType) =>
            !method.IsStatic &&
            method.MethodKind == MethodKind.Ordinary &&
            !method.IsAbstract &&
            SymbolEqualityComparer.Default.Equals(method.ContainingType, containingType) &&
            method.DeclaredAccessibility is Accessibility.Private or Accessibility.Internal;

        private static bool IsPropertyOnTypeHierarchy(IPropertySymbol propertySymbol, INamedTypeSymbol containingType)
        {
            for (var current = containingType; current != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(propertySymbol.ContainingType, current))
                {
                    return true;
                }
            }

            return false;
        }

        private static ImmutableHashSet<string> GetDeclaredDependsOnNavigationNames(IPropertySymbol propertySymbol)
        {
            var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);

            foreach (var attribute in propertySymbol.GetAttributes())
            {
                if (attribute.AttributeClass?.Name is not "AutoBatchLoadDependsOnAttribute")
                {
                    continue;
                }

                if (attribute.ConstructorArguments.Length > 0 &&
                    attribute.ConstructorArguments[0].Value is string navigationName &&
                    !string.IsNullOrEmpty(navigationName))
                {
                    builder.Add(navigationName);
                }
            }

            return builder.ToImmutable();
        }

        private static ImmutableDictionary<string, string?> CreateProperties(string navigationPropertyName) =>
            ImmutableDictionary<string, string?>.Empty.Add(
                "NavigationPropertyName",
                navigationPropertyName);
    }
}
