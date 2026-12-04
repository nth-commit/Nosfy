using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Rules.Engine
{
    /// <summary>
    /// The names that declarations write, for name tests: which syntax declares a name, and
    /// whether the code's author chooses it. A name the author doesn't choose, such as an
    /// override's, follows from somewhere else, so name tests skip it.
    /// </summary>
    public static class Names
    {
        /// <summary>The syntax kinds that declare a name.</summary>
        public static readonly SyntaxKind[] DeclaringKinds =
        {
            SyntaxKind.NamespaceDeclaration,
            SyntaxKind.FileScopedNamespaceDeclaration,
            SyntaxKind.ClassDeclaration,
            SyntaxKind.StructDeclaration,
            SyntaxKind.InterfaceDeclaration,
            SyntaxKind.RecordDeclaration,
            SyntaxKind.RecordStructDeclaration,
            SyntaxKind.EnumDeclaration,
            SyntaxKind.DelegateDeclaration,
            SyntaxKind.EnumMemberDeclaration,
            SyntaxKind.MethodDeclaration,
            SyntaxKind.PropertyDeclaration,
            SyntaxKind.EventDeclaration,
            SyntaxKind.VariableDeclarator,
            SyntaxKind.Parameter,
            SyntaxKind.TypeParameter,
            SyntaxKind.LocalFunctionStatement,
            SyntaxKind.SingleVariableDesignation,
            SyntaxKind.ForEachStatement,
            SyntaxKind.CatchDeclaration,
        };

        /// <summary>
        /// The names a declaration writes, each with the symbol it declares: one, except for a
        /// dotted namespace name, which declares a namespace with each part.
        /// </summary>
        public static IEnumerable<(ISymbol Symbol, SyntaxToken Identifier)> Declared(SyntaxNode node, SemanticModel model, System.Threading.CancellationToken cancellationToken)
        {
            if (node is BaseNamespaceDeclarationSyntax namespaceDeclaration)
            {
                var symbol = model.GetDeclaredSymbol(namespaceDeclaration, cancellationToken) as ISymbol;
                for (var name = namespaceDeclaration.Name; name != null && symbol != null; symbol = symbol.ContainingNamespace)
                {
                    switch (name)
                    {
                        case QualifiedNameSyntax qualified:
                            yield return (symbol, qualified.Right.Identifier);
                            name = qualified.Left;
                            break;
                        case SimpleNameSyntax simple:
                            yield return (symbol, simple.Identifier);
                            name = null;
                            break;
                        default:
                            name = null;
                            break;
                    }
                }

                yield break;
            }

            var identifier = node switch
            {
                BaseTypeDeclarationSyntax type => type.Identifier,
                DelegateDeclarationSyntax @delegate => @delegate.Identifier,
                MethodDeclarationSyntax method => method.Identifier,
                PropertyDeclarationSyntax property => property.Identifier,
                EventDeclarationSyntax @event => @event.Identifier,
                VariableDeclaratorSyntax variable => variable.Identifier,
                ParameterSyntax parameter => parameter.Identifier,
                TypeParameterSyntax typeParameter => typeParameter.Identifier,
                LocalFunctionStatementSyntax function => function.Identifier,
                SingleVariableDesignationSyntax designation => designation.Identifier,
                ForEachStatementSyntax forEach => forEach.Identifier,
                CatchDeclarationSyntax @catch => @catch.Identifier,
                _ => default,
            };

            if (identifier.IsKind(SyntaxKind.None) || identifier.IsMissing)
            {
                yield break;
            }

            if (model.GetDeclaredSymbol(node, cancellationToken) is { } declared)
            {
                yield return (declared, identifier);
            }
        }

        /// <summary>
        /// Whether the author of the code chooses the symbol's name, at this place. A name that
        /// follows from elsewhere doesn't count: an override's, an interface member
        /// implementation's and their parameters', a constructor's, an operator's, an extern
        /// member's, a partial member's implementation, a positional record's parameters (they
        /// name its properties), and what the compiler generates. A symbol declared in several
        /// places counts once, at its first declaration.
        /// </summary>
        public static bool IsChosen(ISymbol symbol, SyntaxToken identifier, Compilation compilation)
        {
            if (symbol.IsImplicitlyDeclared || symbol is IParameterSymbol { IsDiscard: true })
            {
                return false;
            }

            switch (symbol)
            {
                case INamespaceSymbol @namespace:
                    // A namespace that a referenced assembly declares too wasn't named here.
                    if ((compilation.GetCompilationNamespace(@namespace) ?? @namespace).ConstituentNamespaces.Any(n => !SymbolEqualityComparer.Default.Equals(n.ContainingAssembly, compilation.Assembly)))
                    {
                        return false;
                    }

                    break;
                case IMethodSymbol method:
                    if (method.MethodKind is not (MethodKind.Ordinary or MethodKind.LocalFunction) || method.PartialDefinitionPart != null || !IsOwnMember(method))
                    {
                        return false;
                    }

                    break;
                case IPropertySymbol property:
                    if (property.IsIndexer || property.PartialDefinitionPart != null || !IsOwnMember(property))
                    {
                        return false;
                    }

                    break;
                case IEventSymbol @event:
                    if (!IsOwnMember(@event))
                    {
                        return false;
                    }

                    break;
                case IParameterSymbol parameter:
                    if (parameter.ContainingSymbol is IMethodSymbol owner
                        && (owner.PartialDefinitionPart != null || !IsOwnMember(owner) || IsPositionalRecordParameter(parameter, owner)))
                    {
                        return false;
                    }

                    if (parameter.ContainingSymbol is IPropertySymbol indexer && !IsOwnMember(indexer))
                    {
                        return false;
                    }

                    break;
                case ITypeParameterSymbol typeParameter:
                    if (typeParameter.DeclaringMethod is { } declaring && (declaring.PartialDefinitionPart != null || !IsOwnMember(declaring)))
                    {
                        return false;
                    }

                    break;
            }

            // Several declarations, as of a partial type or a namespace: the first one counts.
            var first = symbol.DeclaringSyntaxReferences.FirstOrDefault();
            return first == null
                || (first.SyntaxTree == identifier.SyntaxTree && first.Span.Contains(identifier.Span));
        }

        /// <summary>A member whose name is its own: not an override, an extern member, or an interface member's implementation.</summary>
        private static bool IsOwnMember(ISymbol member)
        {
            if (member.IsOverride || member.IsExtern)
            {
                return false;
            }

            var isExplicit = member switch
            {
                IMethodSymbol method => !method.ExplicitInterfaceImplementations.IsEmpty,
                IPropertySymbol property => !property.ExplicitInterfaceImplementations.IsEmpty,
                IEventSymbol @event => !@event.ExplicitInterfaceImplementations.IsEmpty,
                _ => false,
            };
            if (isExplicit)
            {
                return false;
            }

            if (member.ContainingType is not { } type || member is IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction })
            {
                return true;
            }

            return !type.AllInterfaces.Any(@interface => @interface.GetMembers(member.Name)
                .Any(candidate => SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(candidate), member)));
        }

        private static bool IsPositionalRecordParameter(IParameterSymbol parameter, IMethodSymbol owner) =>
            owner.MethodKind == MethodKind.Constructor
            && owner.ContainingType is { IsRecord: true }
            && parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax().Parent?.Parent is TypeDeclarationSyntax;
    }
}
