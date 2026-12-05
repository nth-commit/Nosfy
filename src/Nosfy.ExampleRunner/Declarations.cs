using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Engine;

namespace Nosfy.ExampleRunner
{
    /// <summary>A symbol declared in an example, with the name that declares it.</summary>
    public sealed record Declaration(ISymbol Symbol, TextSpan Name);

    /// <summary>The symbols an example declares, which a selector example checks.</summary>
    public static class Declarations
    {
        /// <summary>
        /// Every symbol declared by name in <paramref name="model"/>'s tree: namespaces (each
        /// part of a dotted name), types, members, enum members, parameters, type parameters,
        /// locals and local functions. Implicit symbols, such as default constructors and the
        /// properties of a positional record, have no name in the source and aren't included.
        /// </summary>
        public static IEnumerable<Declaration> In(SemanticModel model)
        {
            foreach (var node in model.SyntaxTree.GetRoot().DescendantNodes())
            {
                if (node is BaseNamespaceDeclarationSyntax ns)
                {
                    foreach (var part in ns.Name.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                    {
                        if (model.GetSymbolInfo(part).Symbol is INamespaceSymbol symbol)
                        {
                            yield return new Declaration(symbol, part.Span);
                        }
                    }

                    continue;
                }

                var name = node switch
                {
                    BaseTypeDeclarationSyntax type => type.Identifier,
                    DelegateDeclarationSyntax @delegate => @delegate.Identifier,
                    MethodDeclarationSyntax method => method.Identifier,
                    ConstructorDeclarationSyntax constructor => constructor.Identifier,
                    DestructorDeclarationSyntax destructor => destructor.Identifier,
                    OperatorDeclarationSyntax @operator => @operator.OperatorToken,
                    ConversionOperatorDeclarationSyntax conversion => conversion.Type.GetFirstToken(),
                    PropertyDeclarationSyntax property => property.Identifier,
                    IndexerDeclarationSyntax indexer => indexer.ThisKeyword,
                    EventDeclarationSyntax @event => @event.Identifier,
                    VariableDeclaratorSyntax variable => variable.Identifier,
                    EnumMemberDeclarationSyntax member => member.Identifier,
                    ParameterSyntax parameter => parameter.Identifier,
                    TypeParameterSyntax typeParameter => typeParameter.Identifier,
                    LocalFunctionStatementSyntax function => function.Identifier,
                    SingleVariableDesignationSyntax designation => designation.Identifier,
                    ForEachStatementSyntax forEach => forEach.Identifier,
                    CatchDeclarationSyntax @catch => @catch.Identifier,
                    _ => default,
                };

                if (name.RawKind == 0 || name.IsMissing || name.Span.IsEmpty)
                {
                    continue;
                }

                if (model.GetDeclaredSymbol(node) is { } declared)
                {
                    yield return new Declaration(declared, name.Span);
                }
            }
        }

        /// <summary>The symbol a marked span names: one an example declares there, or one it refers to there.</summary>
        public static ISymbol? At(SemanticModel model, IReadOnlyList<Declaration> declarations, TextSpan span)
        {
            if (declarations.FirstOrDefault(d => d.Name == span) is { } declaration)
            {
                return declaration.Symbol;
            }

            var root = model.SyntaxTree.GetRoot();
            if (span.End > root.FullSpan.End)
            {
                return null;
            }

            for (SyntaxNode? node = root.FindNode(span, getInnermostNodeForTie: true); node != null && node.Span == span; node = node.Parent)
            {
                if (model.GetSymbolInfo(node).Symbol is { } symbol)
                {
                    return symbol;
                }
            }

            return null;
        }

        /// <summary>Equality for declared symbols: by symbol, except namespaces, which compare by name.</summary>
        public static readonly IEqualityComparer<ISymbol> Comparer = new SymbolComparer();

        /// <summary>How a selector example names a symbol: its kind, then its name and where it is.</summary>
        public static string Describe(ISymbol symbol)
        {
            var kind = Kind(symbol);
            if (symbol is IParameterSymbol or ITypeParameterSymbol or ILocalSymbol or IMethodSymbol { MethodKind: MethodKind.LocalFunction })
            {
                var container = SymbolPredicate.Around(symbol.ContainingSymbol).FirstOrDefault();
                var where = container == null ? "" : $" in {Display(container)}";
                return $"{kind} {symbol.Name}{where}";
            }

            return $"{kind} {Display(symbol)}";
        }

        private static string Display(ISymbol symbol) => symbol switch
        {
            INamespaceSymbol => symbol.ToDisplayString(),
            IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } => "a lambda",
            _ => symbol.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
        };

        private static string Kind(ISymbol symbol) => symbol switch
        {
            INamespaceSymbol => "namespace",
            INamedTypeSymbol { IsRecord: true, TypeKind: TypeKind.Struct } => "record struct",
            INamedTypeSymbol { IsRecord: true } => "record",
            INamedTypeSymbol { TypeKind: TypeKind.Class } => "class",
            INamedTypeSymbol { TypeKind: TypeKind.Struct } => "struct",
            INamedTypeSymbol { TypeKind: TypeKind.Interface } => "interface",
            INamedTypeSymbol { TypeKind: TypeKind.Enum } => "enum",
            INamedTypeSymbol { TypeKind: TypeKind.Delegate } => "delegate",
            INamedTypeSymbol => "type",
            IMethodSymbol { MethodKind: MethodKind.Constructor } => "constructor",
            IMethodSymbol { MethodKind: MethodKind.StaticConstructor } => "static constructor",
            IMethodSymbol { MethodKind: MethodKind.Destructor } => "destructor",
            IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator } => "operator",
            IMethodSymbol { MethodKind: MethodKind.Conversion } => "conversion",
            IMethodSymbol { MethodKind: MethodKind.LocalFunction } => "local function",
            IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } => "lambda",
            IMethodSymbol { AssociatedSymbol: not null } => "accessor",
            IMethodSymbol => "method",
            IPropertySymbol { IsIndexer: true } => "indexer",
            IPropertySymbol => "property",
            IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => "enum member",
            IFieldSymbol { IsConst: true } => "const",
            IFieldSymbol => "field",
            IEventSymbol => "event",
            IParameterSymbol => "parameter",
            ITypeParameterSymbol => "type parameter",
            ILocalSymbol { IsConst: true } => "local constant",
            ILocalSymbol => "local",
            _ => symbol.Kind.ToString().ToLowerInvariant(),
        };

        private sealed class SymbolComparer : IEqualityComparer<ISymbol>
        {
            public bool Equals(ISymbol? x, ISymbol? y) =>
                x is INamespaceSymbol || y is INamespaceSymbol
                    ? x is INamespaceSymbol && y is INamespaceSymbol && x.ToDisplayString() == y.ToDisplayString()
                    : SymbolEqualityComparer.Default.Equals(x, y);

            public int GetHashCode(ISymbol symbol) =>
                symbol is INamespaceSymbol ? symbol.ToDisplayString().GetHashCode() : SymbolEqualityComparer.Default.GetHashCode(symbol);
        }
    }
}
