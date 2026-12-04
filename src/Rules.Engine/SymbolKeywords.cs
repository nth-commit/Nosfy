using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Rules.Engine
{
    /// <summary>
    /// Symbol kinds, bare modifiers, `nested` and `any`, as grammar/rules.ebnf defines them. A
    /// bare modifier tests what the symbol is, not which keywords its declaration spells out.
    /// </summary>
    public static class SymbolKeywords
    {
        public static Func<ISymbol, bool> Test(string keyword) => keyword switch
        {
            "namespace" => symbol => symbol is INamespaceSymbol { IsGlobalNamespace: false },
            "type" => symbol => symbol is INamedTypeSymbol { TypeKind: not TypeKind.Error },
            "class" => symbol => symbol is INamedTypeSymbol { TypeKind: TypeKind.Class },
            // System.Void is a struct to the runtime, but `returns struct` means a value.
            "struct" => symbol => symbol is INamedTypeSymbol { TypeKind: TypeKind.Struct, SpecialType: not SpecialType.System_Void },
            "interface" => symbol => symbol is INamedTypeSymbol { TypeKind: TypeKind.Interface },
            "record" => symbol => symbol is INamedTypeSymbol { IsRecord: true },
            "enum" => symbol => symbol is INamedTypeSymbol { TypeKind: TypeKind.Enum },
            "delegate" => symbol => symbol is INamedTypeSymbol { TypeKind: TypeKind.Delegate },
            "member" => IsMember,
            "method" => IsMethod,
            "constructor" => IsConstructor,
            "property" => symbol => symbol is IPropertySymbol,
            "field" => symbol => symbol is IFieldSymbol,
            "event" => symbol => symbol is IEventSymbol,
            "parameter" => symbol => symbol is IParameterSymbol,
            "typeparam" => symbol => symbol is ITypeParameterSymbol,
            "local function" => symbol => symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction },
            "local" => symbol => symbol is ILocalSymbol,

            // Each accessibility keyword tests one part of the declared accessibility, so that
            // `protected internal` and `private protected` combine as in C#.
            "public" => symbol => symbol.DeclaredAccessibility == Accessibility.Public,
            "internal" => symbol => symbol.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal,
            "protected" => symbol => symbol.DeclaredAccessibility is Accessibility.Protected or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal,
            "private" => symbol => symbol.DeclaredAccessibility is Accessibility.Private or Accessibility.ProtectedAndInternal,

            // Roslyn calls namespaces static; the DSL doesn't.
            "static" => symbol => symbol.IsStatic && !(symbol is INamespaceSymbol),
            "abstract" => symbol => symbol.IsAbstract,
            "sealed" => symbol => symbol.IsSealed,
            "virtual" => symbol => symbol.IsVirtual,
            "override" => symbol => symbol.IsOverride,
            "async" => symbol => symbol is IMethodSymbol { IsAsync: true },
            "readonly" => IsReadOnly,
            "partial" => IsPartial,
            "const" => symbol => symbol is IFieldSymbol { IsConst: true } || symbol is ILocalSymbol { IsConst: true },

            "nested" => symbol => symbol is INamedTypeSymbol { ContainingType: not null },
            "any" => _ => true,
            _ => throw new ArgumentException($"'{keyword}' isn't a symbol kind or modifier", nameof(keyword)),
        };

        /// <summary>A method, constructor, property, field or event.</summary>
        private static bool IsMember(ISymbol symbol) =>
            IsMethod(symbol) || IsConstructor(symbol) || symbol is IPropertySymbol || symbol is IFieldSymbol || symbol is IEventSymbol;

        /// <summary>
        /// A method a type declares: ordinary methods, operators, conversions, destructors and
        /// explicit interface implementations. Constructors, accessors, local functions and
        /// lambdas are not methods here.
        /// </summary>
        private static bool IsMethod(ISymbol symbol) => symbol is IMethodSymbol
        {
            MethodKind: not (MethodKind.Constructor or MethodKind.StaticConstructor
                or MethodKind.PropertyGet or MethodKind.PropertySet
                or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise
                or MethodKind.LocalFunction or MethodKind.AnonymousFunction
                or MethodKind.FunctionPointerSignature),
        };

        private static bool IsConstructor(ISymbol symbol) =>
            symbol is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor };

        /// <summary>Readonly fields, readonly structs, readonly struct members, and properties without a setter.</summary>
        private static bool IsReadOnly(ISymbol symbol) => symbol switch
        {
            IFieldSymbol field => field.IsReadOnly,
            INamedTypeSymbol type => type.IsReadOnly,
            IMethodSymbol method => method.IsReadOnly,
            IPropertySymbol property => property.IsReadOnly,
            _ => false,
        };

        /// <summary>A type, method or property declared `partial` in any of its parts.</summary>
        private static bool IsPartial(ISymbol symbol)
        {
            if (symbol is IMethodSymbol method && (method.IsPartialDefinition || method.PartialDefinitionPart != null))
            {
                return true;
            }

            return symbol.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax() is MemberDeclarationSyntax declaration &&
                declaration.Modifiers.Any(SyntaxKind.PartialKeyword));
        }
    }
}
