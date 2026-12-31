using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Geex.Analyzer.Analyzers
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class BannedMediatRAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor MediatRUsageRule = new DiagnosticDescriptor(
            "GEEX001",
            "Prefer MediatX",
            "建议将命名空间 '{0}' 改为 MediatX",
            "Usage",
            DiagnosticSeverity.Info,
            isEnabledByDefault: true,
            description: "MediatR has been deprecated in favor of our custom MediatX.");

        public static readonly DiagnosticDescriptor MediatRTypeUsageRule = new DiagnosticDescriptor(
            "GEEX002",
            "Prefer MediatX types",
            "推荐使用 '{1}' 替代 MediatR 类型 '{0}'",
            "Usage",
            DiagnosticSeverity.Info,
            isEnabledByDefault: true,
            description: "MediatR types have been deprecated in favor of our custom MediatX interfaces.");

        private static readonly ImmutableDictionary<string, string> BannedTypes =
            ImmutableDictionary.CreateRange(new[]
            {
                new KeyValuePair<string, string>("MediatR.IMediator", "MediatX.IMediator"),
                new KeyValuePair<string, string>("MediatR.IRequest", "MediatX.IRequest"),
                new KeyValuePair<string, string>("MediatR.IRequestHandler", "MediatX.IRequestHandler"),
                new KeyValuePair<string, string>("MediatR.INotification", "MediatX.IEvent"),
                new KeyValuePair<string, string>("MediatR.INotificationHandler", "MediatX.IEventHandler")
            });

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(MediatRUsageRule, MediatRTypeUsageRule);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSyntaxNodeAction(AnalyzeUsingDirective, SyntaxKind.UsingDirective);
            context.RegisterSyntaxNodeAction(AnalyzeType, SyntaxKind.IdentifierName, SyntaxKind.GenericName);
        }

        private static void AnalyzeUsingDirective(SyntaxNodeAnalysisContext context)
        {
            var directive = (UsingDirectiveSyntax)context.Node;
            if (directive.Name == null ||
                context.SemanticModel.GetSymbolInfo(directive.Name, context.CancellationToken).Symbol is not INamespaceSymbol ns)
                return;

            var name = ns.ToDisplayString();
            if (name == "MediatR" || name.StartsWith("MediatR.", System.StringComparison.Ordinal))
                context.ReportDiagnostic(Diagnostic.Create(MediatRUsageRule, directive.GetLocation(), name));
        }

        private static void AnalyzeType(SyntaxNodeAnalysisContext context)
        {
            var node = (SimpleNameSyntax)context.Node;
            var name = "MediatR." + node.Identifier.ValueText;
            if (!BannedTypes.TryGetValue(name, out var replacement)) return;
            if (context.SemanticModel.GetSymbolInfo(node, context.CancellationToken).Symbol is INamedTypeSymbol type &&
                type.ContainingType == null && type.ContainingNamespace.ToDisplayString() == "MediatR" &&
                type.Name == node.Identifier.ValueText)
            {
                context.ReportDiagnostic(Diagnostic.Create(MediatRTypeUsageRule, node.Identifier.GetLocation(), name, replacement));
            }
        }
    }
}
