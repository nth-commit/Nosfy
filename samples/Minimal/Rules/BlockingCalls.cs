using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Rules.Engine;

namespace Contoso
{
    // The rules project's half of the generated analyzer: `custom InAsyncCode` and the fix's
    // `custom AwaitTask` in Minimal.rules call these methods.
    partial class Minimal
    {
        /// <summary>A reference in an async method or lambda.</summary>
        private static bool InAsyncCode(Reference reference) =>
            reference.SemanticModel.GetEnclosingSymbol(reference.Syntax.SpanStart, reference.CancellationToken) is IMethodSymbol { IsAsync: true };

        /// <summary>task.Result, or task.Wait(), becomes await task.</summary>
        private static async Task<Document> AwaitTask(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root?.FindNode(diagnostic.Location.SourceSpan).Parent is not MemberAccessExpressionSyntax access)
            {
                return document;
            }

            ExpressionSyntax blocking = access.Parent is InvocationExpressionSyntax call && call.Expression == access ? call : access;
            ExpressionSyntax awaited = SyntaxFactory.AwaitExpression(
                SyntaxFactory.Token(SyntaxKind.AwaitKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                access.Expression.WithoutTrivia());

            // await binds looser than member access: (await task).Length.
            if (blocking.Parent is MemberAccessExpressionSyntax or ElementAccessExpressionSyntax or ConditionalAccessExpressionSyntax)
            {
                awaited = SyntaxFactory.ParenthesizedExpression(awaited);
            }

            return document.WithSyntaxRoot(root.ReplaceNode(blocking, awaited.WithTriviaFrom(blocking)));
        }
    }
}
