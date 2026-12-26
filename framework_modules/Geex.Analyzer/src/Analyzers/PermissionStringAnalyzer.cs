#nullable enable

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Geex.Analyzer.Analyzers
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class PermissionStringAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor InvalidPermissionFormatRule = new DiagnosticDescriptor(
            "GEEX009",
            "Invalid permission string format",
            "权限字符串格式错误 '{0}'。base构造函数接收的最终权限字符串格式应为: <prefix>_<gqlObjectName>_<gqlFieldName>，如: identity_mutation_createUser",
            "Usage",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "Permission strings passing to base constructor must follow the format: <prefix>_<gqlObjectName>_<gqlFieldName>",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public static readonly DiagnosticDescriptor PermissionFieldNotAllowedRule = new DiagnosticDescriptor(
            "GEEX010",
            "Permission strings must be declared as properties",
            "权限字符串 '{0}' 不允许使用字段声明，必须使用属性声明",
            "Usage",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "Permission strings must be declared as properties, not fields");

        private static readonly Regex PermissionValidator =
            new Regex(@"^(?<module>[a-zA-Z0-9]+)_(?<type>[a-zA-Z0-9]+)_(?<field>[a-zA-Z0-9]+)$", RegexOptions.Compiled);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(InvalidPermissionFormatRule, PermissionFieldNotAllowedRule);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                if (start.Compilation.GetTypeByMetadataName("Geex.AppPermission") == null)
                    return;

                var initializers = new ConcurrentDictionary<IMethodSymbol, IInvocationOperation>(SymbolEqualityComparer.Default);
                var declarations = new ConcurrentQueue<IObjectCreationOperation>();
                start.RegisterOperationAction(c =>
                {
                    if (c.ContainingSymbol is IMethodSymbol constructor &&
                        IsPermission(constructor.ContainingType) &&
                        c.Operation is IConstructorBodyOperation
                        {
                            Initializer: IExpressionStatementOperation { Operation: IInvocationOperation call }
                        })
                        initializers.TryAdd(constructor.OriginalDefinition, call);
                }, OperationKind.ConstructorBody);

                start.RegisterSyntaxNodeAction(c => AnalyzeField(c, declarations), SyntaxKind.VariableDeclarator);
                start.RegisterSyntaxNodeAction(c => AnalyzeProperty(c, declarations), SyntaxKind.PropertyDeclaration);

                start.RegisterCompilationEndAction(end =>
                {
                    foreach (var call in initializers.Values)
                        AnalyzeValue(end, call.TargetMethod, call.Arguments, initializers);
                    foreach (var creation in declarations)
                        AnalyzeValue(end, creation.Constructor!, creation.Arguments, initializers);
                });
            });
        }

        private static void AnalyzeField(SyntaxNodeAnalysisContext context, ConcurrentQueue<IObjectCreationOperation> declarations)
        {
            var variable = (VariableDeclaratorSyntax)context.Node;
            if (variable.Parent?.Parent is not FieldDeclarationSyntax ||
                context.SemanticModel.GetDeclaredSymbol(variable, context.CancellationToken) is not IFieldSymbol field ||
                !IsPermission(field.ContainingType))
                return;

            if (field.IsStatic && IsPermission(field.Type))
                context.ReportDiagnostic(Diagnostic.Create(PermissionFieldNotAllowedRule, variable.GetLocation(), field.Name));

            AnalyzeCreation(context, variable.Initializer?.Value, declarations);
        }

        private static void AnalyzeProperty(SyntaxNodeAnalysisContext context, ConcurrentQueue<IObjectCreationOperation> declarations)
        {
            var property = (PropertyDeclarationSyntax)context.Node;
            if (!IsPermission(context.SemanticModel.GetDeclaredSymbol(property, context.CancellationToken)?.ContainingType))
                return;

            var getter = property.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
            var value = property.Initializer?.Value ?? property.ExpressionBody?.Expression ?? getter?.ExpressionBody?.Expression;
            if (value == null && getter?.Body is { Statements.Count: 1 } body && body.Statements[0] is ReturnStatementSyntax statement)
                value = statement.Expression;
            AnalyzeCreation(context, value, declarations);
        }

        private static void AnalyzeCreation(SyntaxNodeAnalysisContext context, ExpressionSyntax? expression,
            ConcurrentQueue<IObjectCreationOperation> declarations)
        {
            while (expression is ParenthesizedExpressionSyntax group)
                expression = group.Expression;
            if (expression is BaseObjectCreationExpressionSyntax &&
                context.SemanticModel.GetOperation(expression, context.CancellationToken) is IObjectCreationOperation
                    { Constructor: { } constructor } creation && IsPermission(constructor.ContainingType))
            {
                declarations.Enqueue(creation);
            }
        }

        // Bind the actual overload and follow its arguments through this/base until the permission value is known.
        private static void AnalyzeValue(CompilationAnalysisContext context, IMethodSymbol constructor,
            ImmutableArray<IArgumentOperation> arguments, IReadOnlyDictionary<IMethodSymbol, IInvocationOperation> initializers)
        {
            var known = new Dictionary<IParameterSymbol, (string Value, Location? Location)>(SymbolEqualityComparer.Default);
            var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            while (visited.Add(constructor.OriginalDefinition))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                foreach (var argument in arguments)
                {
                    if (argument.Parameter is not { } parameter)
                        continue;

                    Location? source = null;
                    var value = Evaluate(argument.Value, known, ref source);
                    if (value == null)
                        continue;

                    // Keep constants from later initializers for composition, but report only values
                    // that depend on the call being analyzed. Each initializer is also checked separately.
                    if (visited.Count == 1)
                        source = argument.Value.Syntax.GetLocation();
                    if (IsPermissionRoot(constructor.ContainingType) && parameter.Name == "value")
                    {
                        if (source != null && !PermissionValidator.IsMatch(value))
                            context.ReportDiagnostic(Diagnostic.Create(InvalidPermissionFormatRule, source, value));
                        return;
                    }
                    known[parameter.OriginalDefinition] = (value, source);
                }

                if (!initializers.TryGetValue(constructor.OriginalDefinition, out var next))
                    return;
                constructor = next.TargetMethod;
                arguments = next.Arguments;
            }
        }

        private static string? Evaluate(IOperation operation,
            Dictionary<IParameterSymbol, (string Value, Location? Location)> known, ref Location? source)
        {
            if (operation.ConstantValue is { HasValue: true, Value: string constant })
                return constant;

            switch (operation)
            {
                case IParameterReferenceOperation parameter when known.TryGetValue(parameter.Parameter.OriginalDefinition, out var bound):
                    source ??= bound.Location;
                    return bound.Value;
                case IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, Type.SpecialType: SpecialType.System_String } addition:
                    var left = Evaluate(addition.LeftOperand, known, ref source);
                    var right = Evaluate(addition.RightOperand, known, ref source);
                    return left == null || right == null ? null : left + right;
                case IInterpolatedStringOperation interpolation:
                    var result = new StringBuilder();
                    foreach (var part in interpolation.Parts)
                    {
                        var expression = part switch
                        {
                            IInterpolatedStringTextOperation text => text.Text,
                            IInterpolationOperation { Alignment: null, FormatString: null } hole => hole.Expression,
                            _ => null
                        };
                        if (expression == null || Evaluate(expression, known, ref source) is not { } value)
                            return null;

                        result.Append(value);
                    }
                    return result.ToString();
                default:
                    return null;
            }
        }

        private static bool IsPermissionRoot(INamedTypeSymbol type) =>
            type.MetadataName is "AppPermission" or "AppPermission`1" && type.ContainingType == null &&
            type.ContainingNamespace.ToDisplayString() == "Geex";

        private static bool IsPermission(ITypeSymbol? type)
        {
            for (var current = type as INamedTypeSymbol; current != null; current = current.BaseType)
                if (IsPermissionRoot(current))
                    return true;

            return false;
        }
    }
}
