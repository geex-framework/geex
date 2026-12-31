using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Geex.Analyzer.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OptionalAssignmentAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "GEEX011";
    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId, "Check whether an edit field was supplied",
        "Check '{0}.HasValue' before assigning its Value so omitted fields keep their current value",
        "Usage", DiagnosticSeverity.Info, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var optional = start.Compilation.GetTypeByMetadataName("HotChocolate.Optional`1");
            if (optional != null)
                start.RegisterSyntaxNodeAction(c => Analyze(c, optional), SyntaxKind.SimpleAssignmentExpression);
        });
    }

    internal static MemberAccessExpressionSyntax Source(AssignmentExpressionSyntax assignment)
    {
        var value = assignment.Right;
        if (value is PostfixUnaryExpressionSyntax suppress && suppress.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            value = suppress.Operand;
        return value is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Value",
            Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax } field } ? field : null;
    }

    private static void Analyze(SyntaxNodeAnalysisContext context, INamedTypeSymbol optional)
    {
        var assignment = (AssignmentExpressionSyntax)context.Node;
        if (assignment.Parent is not ExpressionStatementSyntax { Parent: BlockSyntax { Parent: MethodDeclarationSyntax } body } statement ||
            Source(assignment) is not { } field) return;

        var model = context.SemanticModel;
        var token = context.CancellationToken;
        if (model.GetSymbolInfo(field.Expression, token).Symbol is not IParameterSymbol ||
            model.GetSymbolInfo(field, token).Symbol is not IPropertySymbol property ||
            !SymbolEqualityComparer.Default.Equals(property.Type.OriginalDefinition, optional) ||
            model.GetSymbolInfo(assignment.Left, token).Symbol is not IPropertySymbol) return;

        // Restrict the fix to the first direct read. Earlier checks may already establish presence or reject omission.
        if (body.Statements.TakeWhile(s => s != statement).SelectMany(s => s.DescendantNodes())
            .OfType<MemberAccessExpressionSyntax>().Any(access => access.IsEquivalentTo(field))) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, assignment.GetLocation(), field.ToString()));
    }
}
