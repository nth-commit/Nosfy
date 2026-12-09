using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nosfy.Engine
{
    /// <summary>
    /// Modifier keywords as a declaration spells them, and where C# allows a declaration to spell
    /// one. `modifier M` tests the keyword as written, and `require modifier M` tests only the
    /// declarations that could spell M without changing what they are.
    /// </summary>
    public static class Modifiers
    {
        /// <summary>The modifier tokens of each of the symbol's declarations: a partial type has several.</summary>
        public static IEnumerable<SyntaxTokenList> Lists(ISymbol symbol, System.Threading.CancellationToken cancellationToken = default)
        {
            foreach (var reference in symbol.DeclaringSyntaxReferences)
            {
                if (ListOf(reference.GetSyntax(cancellationToken)) is { } list)
                {
                    yield return list;
                }
            }
        }

        /// <summary>The modifier tokens of a declaration's syntax; null for syntax that has none.</summary>
        public static SyntaxTokenList? ListOf(SyntaxNode declaration) => declaration switch
        {
            MemberDeclarationSyntax member => member.Modifiers,
            AccessorDeclarationSyntax accessor => accessor.Modifiers,
            LocalFunctionStatementSyntax function => function.Modifiers,

            // A field's or field-like event's variables share their declaration's modifiers, and
            // a local's share its statement's.
            VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax field } => field.Modifiers,
            VariableDeclaratorSyntax { Parent.Parent: LocalDeclarationStatementSyntax local } => local.Modifiers,
            _ => null,
        };

        /// <summary>Whether any of the symbol's declarations spells <paramref name="keyword"/>.</summary>
        public static bool Spells(ISymbol symbol, string keyword)
        {
            var kind = KindOf(keyword);
            return Lists(symbol).Any(list => list.Any(kind));
        }

        /// <summary>
        /// `modifier=K`: whether the symbol's declaration writes K. A symbol from a referenced
        /// assembly has no declaration to read, so it writes K when K is what the compiler records
        /// and C# doesn't imply it: a const isn't static, a struct isn't sealed, and an interface
        /// member isn't abstract.
        /// </summary>
        public static bool Writes(ISymbol symbol, string keyword)
        {
            if (IsGenerated(symbol))
            {
                return false;
            }

            if (!symbol.DeclaringSyntaxReferences.IsEmpty)
            {
                return Spells(symbol, keyword);
            }

            var inInterface = symbol.ContainingType is { TypeKind: TypeKind.Interface };
            switch (keyword)
            {
                case "static":
                    return symbol.IsStatic && symbol is not INamespaceSymbol && symbol is not IFieldSymbol { IsConst: true };
                case "abstract":
                    return symbol.IsAbstract && !inInterface && symbol is not INamedTypeSymbol { TypeKind: TypeKind.Interface };
                case "sealed":
                    return symbol is INamedTypeSymbol { TypeKind: TypeKind.Class, IsSealed: true, IsStatic: false } || (symbol.IsSealed && symbol.IsOverride);
                case "virtual":
                    return symbol.IsVirtual && !inInterface;
                case "override":
                    return symbol.IsOverride;
                case "readonly":
                    return symbol is IFieldSymbol { IsReadOnly: true, IsConst: false } or INamedTypeSymbol { TypeKind: TypeKind.Struct, IsReadOnly: true };
                case "const":
                    return symbol is IFieldSymbol { IsConst: true, ContainingType.TypeKind: not TypeKind.Enum };
                default:
                    // `async` and `partial` don't survive compilation.
                    return false;
            }
        }

        /// <summary>The accessibility an `access=` value names; null for any other word.</summary>
        public static Accessibility? AccessibilityOf(string keyword) => keyword switch
        {
            "public" => Accessibility.Public,
            "internal" => Accessibility.Internal,
            "protected" => Accessibility.Protected,
            "private" => Accessibility.Private,
            "private_protected" => Accessibility.ProtectedAndInternal,
            "protected_internal" => Accessibility.ProtectedOrInternal,
            _ => null,
        };

        /// <summary>
        /// Whether a declaration has what `require modifier=K` or `require access=A` asks for: the
        /// keyword written.
        /// </summary>
        public static bool Has(ISymbol symbol, string keyword) => AccessibilityOf(keyword) != null || keyword == "none"
            ? WrittenAccess(symbol) == keyword
            : Spells(symbol, keyword);

        /// <summary>
        /// `access=A`: the accessibility keywords the symbol's declaration writes, as an `access=`
        /// value: "private_protected" for `private protected`, and "none" when it writes none, as a
        /// field with no keyword or any local. A symbol from a referenced assembly has no
        /// declaration to read, so it writes what the compiler records, except where C# implies
        /// it: an interface or enum member's public, and an accessor's own property's. A member
        /// the compiler generates in source, such as a default constructor, has no declaration, so
        /// it writes no value at all, not even "none": null.
        /// </summary>
        public static string? WrittenAccess(ISymbol symbol)
        {
            if (IsGenerated(symbol))
            {
                return null;
            }

            if (!symbol.DeclaringSyntaxReferences.IsEmpty)
            {
                var written = Lists(symbol).SelectMany(list => list).Select(token => token.Kind()).ToList();
                var isPrivate = written.Contains(SyntaxKind.PrivateKeyword);
                var isProtected = written.Contains(SyntaxKind.ProtectedKeyword);
                var isInternal = written.Contains(SyntaxKind.InternalKeyword);
                return written.Contains(SyntaxKind.PublicKeyword) ? "public"
                    : isPrivate && isProtected ? "private_protected"
                    : isProtected && isInternal ? "protected_internal"
                    : isPrivate ? "private"
                    : isProtected ? "protected"
                    : isInternal ? "internal"
                    : "none";
            }

            var implied = symbol is INamespaceSymbol or ILocalSymbol or IParameterSymbol or ITypeParameterSymbol
                || (symbol.ContainingType is { TypeKind: TypeKind.Interface or TypeKind.Enum } && symbol.DeclaredAccessibility == Accessibility.Public)
                || (symbol is IMethodSymbol { AssociatedSymbol: { } property } && property.DeclaredAccessibility == symbol.DeclaredAccessibility);
            return implied ? "none" : symbol.DeclaredAccessibility switch
            {
                Accessibility.Public => "public",
                Accessibility.Internal => "internal",
                Accessibility.Protected => "protected",
                Accessibility.Private => "private",
                Accessibility.ProtectedAndInternal => "private_protected",
                Accessibility.ProtectedOrInternal => "protected_internal",
                _ => "none",
            };
        }

        /// <summary>
        /// Whether the compiler generated the symbol in source code, as a default constructor or a
        /// record's `Equals`: no code writes it, so no test of how it is written holds.
        /// </summary>
        public static bool IsGenerated(ISymbol symbol) =>
            symbol.IsImplicitlyDeclared && symbol.Locations.Any(location => location.IsInSource);

        /// <summary>The keyword's token kind; `partial` and `async` are contextual keywords.</summary>
        public static SyntaxKind KindOf(string keyword) => SyntaxFacts.GetKeywordKind(keyword) is var kind && kind != SyntaxKind.None
            ? kind
            : SyntaxFacts.GetContextualKeywordKind(keyword);

        /// <summary>
        /// Whether C# allows the symbol's declaration to spell <paramref name="keyword"/>, where the
        /// keyword doesn't follow from the declaration already: a struct is sealed without saying
        /// so, and can't say it. A declaration the code doesn't write, such as a record's
        /// generated members, can't spell anything.
        /// </summary>
        public static bool CanSpell(ISymbol symbol, string keyword)
        {
            // A declaration without a modifier list, as a record's positional property written as
            // a parameter, can't spell a keyword either.
            if (symbol.IsImplicitlyDeclared || !symbol.DeclaringSyntaxReferences.Any(reference => ListOf(reference.GetSyntax()) != null))
            {
                return false;
            }

            var type = symbol as INamedTypeSymbol;
            var container = symbol.ContainingType;
            var isMember = symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol or IEventSymbol;
            var inClass = container is { TypeKind: TypeKind.Class };
            switch (keyword)
            {
                case "sealed":
                    return type is { TypeKind: TypeKind.Class, IsStatic: false, IsAbstract: false }
                        || (isMember && symbol.IsOverride);
                case "abstract":
                    return type is { TypeKind: TypeKind.Class, IsStatic: false, IsSealed: false }
                        || (isMember && inClass && container!.IsAbstract && !symbol.IsStatic && symbol.DeclaredAccessibility != Accessibility.Private);
                case "virtual":
                    return isMember && inClass && !container!.IsSealed && !container.IsStatic
                        && !symbol.IsStatic && !symbol.IsOverride && symbol.DeclaredAccessibility != Accessibility.Private;
                case "override":
                    // Whether a member overrides is up to its base type, so only an override can say it.
                    return isMember && symbol.IsOverride;
                case "static":
                    return type is { TypeKind: TypeKind.Class, IsAbstract: false, IsSealed: false }
                        || (isMember && !symbol.IsOverride && !symbol.IsVirtual && !symbol.IsAbstract && !(symbol is IPropertySymbol { IsIndexer: true }))
                        || symbol is IFieldSymbol { IsConst: false } && container is { TypeKind: not TypeKind.Enum }
                        || symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction };
                case "async":
                    return symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.LocalFunction, IsAbstract: false, IsExtern: false } method
                        && HasBody(method);
                case "readonly":
                    return symbol is IFieldSymbol { IsConst: false } && container is { TypeKind: TypeKind.Class or TypeKind.Struct }
                        || type is { TypeKind: TypeKind.Struct }
                        || (symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol) && container is { TypeKind: TypeKind.Struct } && !symbol.IsStatic;
                case "partial":
                    return type is { TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Interface };
                case "const":
                    // A const needs a constant value, so no declaration can just add the keyword.
                    return false;
                case "public":
                case "internal":
                case "protected":
                case "private":
                    return CanSpellAccessibility(symbol, keyword);
                case "private_protected":
                case "protected_internal":
                    return CanSpellAccessibility(symbol, "protected");
                default:
                    return false;
            }
        }

        private static bool CanSpellAccessibility(ISymbol symbol, string keyword)
        {
            if (symbol is INamedTypeSymbol type)
            {
                // A top-level type is public or internal.
                return type.ContainingType == null
                    ? keyword is "public" or "internal"
                    : CanBeProtected(type.ContainingType, keyword);
            }

            var container = symbol.ContainingType;
            if (container == null || container.TypeKind == TypeKind.Enum)
            {
                return false;
            }

            switch (symbol)
            {
                case IMethodSymbol { MethodKind: MethodKind.StaticConstructor or MethodKind.Destructor or MethodKind.ExplicitInterfaceImplementation or MethodKind.LocalFunction }:
                case IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion }:
                    return false;
                case IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.Constructor }:
                case IPropertySymbol:
                case IEventSymbol:
                case IFieldSymbol:
                    // An override keeps its base member's accessibility; an explicit implementation has none.
                    return !symbol.IsOverride && !IsExplicitImplementation(symbol) && CanBeProtected(container, keyword);
                default:
                    return false;
            }
        }

        /// <summary>A struct or static class can't have protected members.</summary>
        private static bool CanBeProtected(INamedTypeSymbol container, string keyword) =>
            keyword != "protected" || (container.TypeKind != TypeKind.Struct && !container.IsStatic);

        private static bool IsExplicitImplementation(ISymbol symbol) => symbol switch
        {
            IPropertySymbol property => !property.ExplicitInterfaceImplementations.IsEmpty,
            IEventSymbol @event => !@event.ExplicitInterfaceImplementations.IsEmpty,
            _ => false,
        };

        private static bool HasBody(IMethodSymbol method) =>
            method.DeclaringSyntaxReferences.Any(r => r.GetSyntax() switch
            {
                BaseMethodDeclarationSyntax declaration => declaration.Body != null || declaration.ExpressionBody != null,
                LocalFunctionStatementSyntax function => function.Body != null || function.ExpressionBody != null,
                _ => false,
            });
    }
}
