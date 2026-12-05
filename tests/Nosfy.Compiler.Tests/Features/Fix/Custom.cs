using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Contoso.Fix
{
    // The rules project's half of the generated analyzer: a fix's `custom Name` calls these methods.
    partial class Custom
    {
        // System.Console.WriteLine(x) -> System.Diagnostics.Debug.WriteLine(x).
        private static async Task<Document> UseDebug(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = (await document.GetSyntaxRootAsync(cancellationToken))!;
            var name = root.FindNode(diagnostic.Location.SourceSpan);
            if (name.Parent is not MemberAccessExpressionSyntax access)
            {
                return document;
            }

            var debug = SyntaxFactory.ParseExpression("System.Diagnostics.Debug").WithTriviaFrom(access.Expression);
            return document.WithSyntaxRoot(root.ReplaceNode(access.Expression, debug));
        }

        // [Obsolete] -> [EditorBrowsable(EditorBrowsableState.Never)].
        private static async Task<Document> HideFromEditor(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = (await document.GetSyntaxRootAsync(cancellationToken))!;
            var attribute = root.FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<AttributeSyntax>();
            if (attribute == null)
            {
                return document;
            }

            var hidden = SyntaxFactory.Attribute(
                SyntaxFactory.ParseName("System.ComponentModel.EditorBrowsable"),
                SyntaxFactory.ParseAttributeArgumentList("(System.ComponentModel.EditorBrowsableState.Never)"));
            return document.WithSyntaxRoot(root.ReplaceNode(attribute, hidden.WithTriviaFrom(attribute)));
        }

        private static Task<Document> Nothing(Document document, Diagnostic diagnostic, CancellationToken cancellationToken) =>
            Task.FromResult(document);
    }
}
