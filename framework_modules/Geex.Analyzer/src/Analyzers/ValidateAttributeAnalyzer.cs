using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Geex.Analyzer.Analyzers
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class ValidateAttributeAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor InvalidValidateRuleRule = new DiagnosticDescriptor(
            "GEEX008",
            "Invalid ValidateRule usage",
            "无效的 ValidateRule 声明 '{0}'. 请核对工厂名称和参数",
            "Usage",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "ValidateAttribute must use valid ValidateRule method names.");

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(InvalidValidateRuleRule);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                var attribute = start.Compilation.GetTypeByMetadataName("Geex.Validation.ValidateAttribute");
                var rules = start.Compilation.GetTypeByMetadataName("Geex.Validation.ValidateRule");
                if (attribute == null || rules == null) return;

                var factories = rules.GetMembers().OfType<IMethodSymbol>()
                    .Where(method => method.IsStatic && method.DeclaredAccessibility == Accessibility.Public &&
                                     method.MethodKind == MethodKind.Ordinary &&
                                     SymbolEqualityComparer.Default.Equals(method.ReturnType.BaseType, rules))
                    .ToImmutableDictionary(method => method.Name);
                start.RegisterSyntaxNodeAction(c => AnalyzeAttribute(c, attribute, factories), SyntaxKind.Attribute);
            });
        }

        private static void AnalyzeAttribute(SyntaxNodeAnalysisContext context, INamedTypeSymbol attribute,
            ImmutableDictionary<string, IMethodSymbol> factories)
        {
            var node = (AttributeSyntax)context.Node;
            if (node.ArgumentList == null ||
                context.SemanticModel.GetSymbolInfo(node, context.CancellationToken).Symbol is not IMethodSymbol ctor ||
                !SymbolEqualityComparer.Default.Equals(ctor.ContainingType, attribute)) return;

            var args = node.ArgumentList.Arguments;
            var key = args.FirstOrDefault(arg => arg.NameColon?.Name.Identifier.ValueText == "ruleKey") ??
                      args.FirstOrDefault(arg => arg.NameColon == null && arg.NameEquals == null);
            if (key == null) return;
            var constant = context.SemanticModel.GetConstantValue(key.Expression, context.CancellationToken);
            if (!constant.HasValue || constant.Value is not string value) return;

            var rule = value.Split('?')[0];
            var location = key.Expression is InvocationExpressionSyntax invocation &&
                           invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is MemberAccessExpressionSyntax member
                ? member.Name.GetLocation()
                : key.Expression.GetLocation();
            if (!factories.TryGetValue(rule, out var factory))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidValidateRuleRule, location, rule));
                return;
            }

            // Encoded keys are decoded by the runtime. Only inspect actual attribute constants here.
            if (value.Contains("?") || context.SemanticModel.GetOperation(node, context.CancellationToken)
                is not IAttributeOperation { Operation: IObjectCreationOperation creation }) return;
            var arguments = creation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "parameters")?.Value;
            while (arguments is IConversionOperation conversion) arguments = conversion.Operand;
            var values = arguments switch
            {
                IArrayCreationOperation { Initializer: { } array } => array.ElementValues,
                ICollectionExpressionOperation collection => collection.Elements,
                _ => ImmutableArray<IOperation>.Empty
            };
            for (var i = 0; i < factory.Parameters.Length; i++)
            {
                var parameter = factory.Parameters[i];
                if (i >= values.Length ? parameter.IsOptional : Compatible(parameter.Type, values[i])) continue;
                context.ReportDiagnostic(Diagnostic.Create(InvalidValidateRuleRule, location, $"{rule}({parameter.Name})"));
                return;
            }
            if (values.Length > factory.Parameters.Length)
                context.ReportDiagnostic(Diagnostic.Create(InvalidValidateRuleRule, location, $"{rule}(#{factory.Parameters.Length + 1})"));
        }

        private static bool Compatible(ITypeSymbol target, IOperation argument)
        {
            while (argument is IConversionOperation conversion) argument = conversion.Operand;
            if (argument.ConstantValue is { HasValue: true, Value: null }) return false;
            // The generic bounds and dates bind after JSON conversion to the actual input type.
            if (argument.Type == null || target is ITypeParameterSymbol || !argument.ConstantValue.HasValue) return true;
            return target.SpecialType switch
            {
                SpecialType.System_Boolean or SpecialType.System_String => argument.Type.SpecialType == target.SpecialType,
                SpecialType.System_Int32 => argument.ConstantValue.Value is sbyte or byte or short or ushort or int
                    or uint and <= int.MaxValue or long and >= int.MinValue and <= int.MaxValue or ulong and <= int.MaxValue,
                _ => true
            };
        }
    }
}
