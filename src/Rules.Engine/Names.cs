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
                // The last part first: it names the namespace the declaration declares, and each
                // part before it names the namespace around that one.
                var symbol = model.GetDeclaredSymbol(namespaceDeclaration, cancellationToken) as ISymbol;
                foreach (var part in Identifiers(node))
                {
                    if (symbol == null)
                    {
                        yield break;
                    }

                    yield return (symbol, part);
                    symbol = symbol.ContainingNamespace;
                }

                yield break;
            }

            var identifiers = Identifiers(node);
            if (identifiers.Count > 0 && model.GetDeclaredSymbol(node, cancellationToken) is { } declared)
            {
                yield return (declared, identifiers[0]);
            }
        }

        /// <summary>
        /// The names a declaration writes, read from its syntax alone: one, or each part of a
        /// dotted namespace name, the last part first. Name tests read only these, so they can
        /// rule a declaration out before its symbol is looked up.
        /// </summary>
        public static IReadOnlyList<SyntaxToken> Identifiers(SyntaxNode node)
        {
            if (node is BaseNamespaceDeclarationSyntax namespaceDeclaration)
            {
                var parts = new List<SyntaxToken>();
                for (var name = namespaceDeclaration.Name; name != null;)
                {
                    switch (name)
                    {
                        case QualifiedNameSyntax qualified:
                            parts.Add(qualified.Right.Identifier);
                            name = qualified.Left;
                            break;
                        case SimpleNameSyntax simple:
                            parts.Add(simple.Identifier);
                            name = null;
                            break;
                        default:
                            name = null;
                            break;
                    }
                }

                return parts;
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

            return identifier.IsKind(SyntaxKind.None) || identifier.IsMissing
                ? System.Array.Empty<SyntaxToken>()
                : new[] { identifier };
        }

        /// <summary>The kinds of symbol a declaration of syntax kind <paramref name="kind"/> can declare.</summary>
        internal static SymbolKinds KindsDeclaredBy(SyntaxKind kind) => kind switch
        {
            SyntaxKind.NamespaceDeclaration or SyntaxKind.FileScopedNamespaceDeclaration => SymbolKinds.Namespace,
            SyntaxKind.ClassDeclaration or SyntaxKind.RecordDeclaration => SymbolKinds.Class,
            SyntaxKind.StructDeclaration or SyntaxKind.RecordStructDeclaration => SymbolKinds.Struct,
            SyntaxKind.InterfaceDeclaration => SymbolKinds.Interface,
            SyntaxKind.EnumDeclaration => SymbolKinds.Enum,
            SyntaxKind.DelegateDeclaration => SymbolKinds.Delegate,
            SyntaxKind.EnumMemberDeclaration => SymbolKinds.ConstField,
            SyntaxKind.MethodDeclaration => SymbolKinds.Method,
            SyntaxKind.PropertyDeclaration => SymbolKinds.Property,
            SyntaxKind.EventDeclaration => SymbolKinds.Event,
            SyntaxKind.VariableDeclarator => SymbolKinds.Fields | SymbolKinds.Event | SymbolKinds.Locals,
            SyntaxKind.Parameter => SymbolKinds.Parameter,
            SyntaxKind.TypeParameter => SymbolKinds.TypeParameter,
            SyntaxKind.LocalFunctionStatement => SymbolKinds.LocalFunction,
            SyntaxKind.SingleVariableDesignation or SyntaxKind.ForEachStatement or SyntaxKind.CatchDeclaration => SymbolKinds.Locals,
            _ => SymbolKinds.All,
        };

        /// <summary>The kinds of symbol a declaration's syntax can declare, read from the syntax alone.</summary>
        internal static SymbolKinds KindsDeclaredBy(SyntaxNode node) => node switch
        {
            BaseNamespaceDeclarationSyntax => SymbolKinds.Namespace,
            ClassDeclarationSyntax => SymbolKinds.Class,
            RecordDeclarationSyntax record => record.IsKind(SyntaxKind.RecordStructDeclaration) ? SymbolKinds.Struct : SymbolKinds.Class,
            StructDeclarationSyntax => SymbolKinds.Struct,
            InterfaceDeclarationSyntax => SymbolKinds.Interface,
            EnumDeclarationSyntax => SymbolKinds.Enum,
            DelegateDeclarationSyntax => SymbolKinds.Delegate,
            EnumMemberDeclarationSyntax => SymbolKinds.ConstField,
            MethodDeclarationSyntax => SymbolKinds.Method,
            PropertyDeclarationSyntax => SymbolKinds.Property,
            EventDeclarationSyntax => SymbolKinds.Event,
            VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax field } =>
                field.Modifiers.Any(SyntaxKind.ConstKeyword) ? SymbolKinds.ConstField : SymbolKinds.Field,
            VariableDeclaratorSyntax { Parent.Parent: EventFieldDeclarationSyntax } => SymbolKinds.Event,
            VariableDeclaratorSyntax { Parent.Parent: LocalDeclarationStatementSyntax local } => local.IsConst ? SymbolKinds.ConstLocal : SymbolKinds.Local,
            VariableDeclaratorSyntax => SymbolKinds.Local,
            ParameterSyntax => SymbolKinds.Parameter,
            TypeParameterSyntax => SymbolKinds.TypeParameter,
            LocalFunctionStatementSyntax => SymbolKinds.LocalFunction,
            SingleVariableDesignationSyntax or ForEachStatementSyntax or CatchDeclarationSyntax => SymbolKinds.Locals,
            _ => SymbolKinds.All,
        };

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
