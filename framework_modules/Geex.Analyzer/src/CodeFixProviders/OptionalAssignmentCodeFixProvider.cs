using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using Geex.Analyzer.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace Geex.Analyzer.CodeFixProviders;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(OptionalAssignmentCodeFixProvider)), Shared]
public sealed class OptionalAssignmentCodeFixProvider : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds { get; } =
        ImmutableArray.Create(OptionalAssignmentAnalyzer.DiagnosticId);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        foreach (var diagnostic in context.Diagnostics)
        {
            if (root?.FindNode(diagnostic.Location.SourceSpan) is not AssignmentExpressionSyntax assignment ||
                assignment.Parent is not ExpressionStatementSyntax statement ||
                OptionalAssignmentAnalyzer.Source(assignment) is not { } field) continue;

            var condition = SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                field.WithoutTrivia(), SyntaxFactory.IdentifierName("HasValue"));
            var guarded = SyntaxFactory.IfStatement(condition, statement.WithoutTrivia())
                .WithTriviaFrom(statement).WithAdditionalAnnotations(Formatter.Annotation);
            context.RegisterCodeFix(CodeAction.Create(
                "Assign only supplied fields (including explicit null)",
                _ => Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(statement, guarded))),
                nameof(OptionalAssignmentCodeFixProvider)), diagnostic);
        }
    }
}
