using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Simplification;

namespace Contoso
{
    // The rules project's half of the generated analyzer: the fix's `custom AddControllerBase` in
    // Architecture.rules calls this method.
    partial class Architecture
    {
        /// <summary>
        /// Makes the class that holds the flagged [ApiController] derive from ControllerBase, ahead
        /// of the interfaces it implements. A class with a base class of its own is left alone.
        /// </summary>
        private static async Task<Document> AddControllerBase(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            var type = root?.FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<ClassDeclarationSyntax>();
            if (root == null || model == null || type == null
                || model.GetDeclaredSymbol(type, cancellationToken) is not { } symbol
                || symbol.BaseType is { SpecialType: not SpecialType.System_Object })
            {
                return document;
            }

            // Written in full; the simplifier adds the using it needs and shortens it.
            var controllerBase = SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName("global::Microsoft.AspNetCore.Mvc.ControllerBase"))
                .WithAdditionalAnnotations(Simplifier.Annotation, Simplifier.AddImportsAnnotation);
            ClassDeclarationSyntax changed;
            if (type.BaseList is { } bases)
            {
                changed = type.WithBaseList(bases.WithTypes(bases.Types.Insert(0, controllerBase)));
            }
            else
            {
                // The base list takes the space before the brace.
                var last = type.ParameterList?.GetLastToken() ?? type.TypeParameterList?.GetLastToken() ?? type.Identifier;
                var list = SyntaxFactory.BaseList(SyntaxFactory.SingletonSeparatedList<BaseTypeSyntax>(controllerBase.WithTrailingTrivia(last.TrailingTrivia)))
                    .WithColonToken(SyntaxFactory.Token(SyntaxKind.ColonToken).WithLeadingTrivia(SyntaxFactory.Space).WithTrailingTrivia(SyntaxFactory.Space));
                changed = type.ReplaceToken(last, last.WithTrailingTrivia()).WithBaseList(list);
            }

            var result = document.WithSyntaxRoot(root.ReplaceNode(type, changed));
            result = await ImportAdder.AddImportsAsync(result, Simplifier.AddImportsAnnotation, cancellationToken: cancellationToken).ConfigureAwait(false);
            return await Simplifier.ReduceAsync(result, Simplifier.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }
}
