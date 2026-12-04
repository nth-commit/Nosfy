using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Rules.Engine;

namespace Contoso
{
    // The rules project's half of the generated analyzer: `custom BlocksInAsync` and the fix's
    // `custom AwaitTask` in Minimal.rules call these methods.
    partial class Minimal
    {
        /// <summary>
        /// Task.Result or Task.Wait() in an async method or lambda. Runs once per compilation, so
        /// Task is looked up once; the returned test runs for each reference.
        /// </summary>
        private static Func<Reference, bool> BlocksInAsync(Compilation compilation)
        {
            var task = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
            return reference =>
                reference.Symbol is IPropertySymbol { Name: "Result" } or IMethodSymbol { Name: "Wait" }
                && IsTask(reference.Symbol.ContainingType, task)
                && reference.SemanticModel.GetEnclosingSymbol(reference.Syntax.SpanStart, reference.CancellationToken) is IMethodSymbol { IsAsync: true };
        }

        private static bool IsTask(ITypeSymbol? type, INamedTypeSymbol? task)
        {
            for (var current = type; current != null && task != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, task))
                {
                    return true;
                }
            }

            return false;
        }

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
