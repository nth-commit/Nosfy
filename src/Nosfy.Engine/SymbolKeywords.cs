using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nosfy.Engine
{
    /// <summary>
    /// Symbol kinds, `access=` values, `nested` and `any`, as nosfy.ebnf defines them.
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
            "type_parameter" => symbol => symbol is ITypeParameterSymbol,
            "local_function" => symbol => symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction },
            "local" => symbol => symbol is ILocalSymbol,

            // The accessibility C# works out, defaults included: a member without a keyword is
            // private, a top-level type without one internal, and an interface member public.
            "public" or "internal" or "protected" or "private" or "private_protected" or "protected_internal" =>
                symbol => symbol.DeclaredAccessibility == Modifiers.AccessibilityOf(keyword),

            "nested" => symbol => symbol is INamedTypeSymbol { ContainingType: not null },
            "any" => _ => true,
            _ => throw new ArgumentException($"'{keyword}' isn't a symbol kind or accessibility", nameof(keyword)),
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
    }
}
