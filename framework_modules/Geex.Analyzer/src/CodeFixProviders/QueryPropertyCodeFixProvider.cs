#nullable enable

using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Analyzer.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace Geex.Analyzer.CodeFixProviders;

/// <summary>为直接的 GraphQL 筛选属性提供显式后置筛选.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(QueryPropertyCodeFixProvider)), Shared]
public sealed class QueryPropertyCodeFixProvider : CodeFixProvider
{
    /// <inheritdoc/>
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = [QueryPropertyDiagnostics.Id];

    /// <inheritdoc/>
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc/>
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var token = context.CancellationToken;
        if (await context.Document.GetSyntaxRootAsync(token).ConfigureAwait(false) is not CompilationUnitSyntax root)
            return;
        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.ContainsKey(QueryPropertyDiagnostics.Fixable)) continue;
            var invocation = root.FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<InvocationExpressionSyntax>();
            if (invocation?.Expression is not MemberAccessExpressionSyntax { Name: IdentifierNameSyntax name } ||
                name.Identifier.ValueText != "Field" || invocation.ArgumentList.Arguments.Count != 1 ||
                invocation.ArgumentList.Arguments[0].Expression is not LambdaExpressionSyntax lambda) continue;
            var body = lambda.Body;
            while (body is ParenthesizedExpressionSyntax parentheses) body = parentheses.Expression;
            if (body is not MemberAccessExpressionSyntax) continue;

            var marker = new SyntaxAnnotation();
            var replacement = invocation.ReplaceNode(name, SyntaxFactory.IdentifierName("PostFilterField").WithTriviaFrom(name))
                .WithAdditionalAnnotations(marker);
            var updated = root.ReplaceNode(invocation, replacement);
            var document = context.Document.WithSyntaxRoot(updated);
            if (!await BindsToPostFilter(document, marker, token).ConfigureAwait(false))
            {
                var import = SyntaxFactory.UsingDirective(SyntaxFactory.ParseName("HotChocolate.Types"))
                    .WithAdditionalAnnotations(Formatter.Annotation);
                document = context.Document.WithSyntaxRoot(updated.AddUsings(import));
                if (!await BindsToPostFilter(document, marker, token).ConfigureAwait(false)) continue;
            }

            context.RegisterCodeFix(CodeAction.Create("使用 PostFilterField 在受限候选集上筛选",
                _ => Task.FromResult(document), nameof(QueryPropertyCodeFixProvider)), diagnostic);
        }
    }

    private static async Task<bool> BindsToPostFilter(Document document, SyntaxAnnotation marker, CancellationToken token)
    {
        var model = await document.GetSemanticModelAsync(token).ConfigureAwait(false);
        if (model == null) return false;
        var root = await model.SyntaxTree.GetRootAsync(token).ConfigureAwait(false);
        var call = root.GetAnnotatedNodes(marker).Single();
        return model.GetSymbolInfo(call, token).Symbol is IMethodSymbol { Name: "PostFilterField" } method &&
            SymbolEqualityComparer.Default.Equals(method.ContainingType,
                model.Compilation.GetTypeByMetadataName("HotChocolate.Types.GeexFilterFieldExtensions"));
    }
}
