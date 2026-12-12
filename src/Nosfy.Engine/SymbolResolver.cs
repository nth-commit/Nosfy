using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
{
    /// <summary>
    /// Resolves a dotted symbol reference the way a C# cref resolves: the longest
    /// prefix that names a type, then nested types or a member of that type. A
    /// reference that names no type or member may name a namespace.
    /// </summary>
    public static class SymbolResolver
    {
        /// <returns>
        /// The type, every overload of the member, or the namespace; empty when nothing matches.
        /// For a reference with type arguments, the generic definition; <see cref="TypeArguments"/>
        /// holds the arguments.
        /// </returns>
        public static ImmutableArray<ISymbol> Resolve(Compilation compilation, string reference)
        {
            reference = TypeArguments.Split(reference, out _);
            var member = ResolveTypeOrMember(compilation, reference);
            if (!member.IsEmpty)
            {
                return member;
            }

            return Namespace(compilation, reference) is { } ns ? ImmutableArray.Create<ISymbol>(ns) : ImmutableArray<ISymbol>.Empty;
        }

        /// <returns>The namespace named <paramref name="name"/>, merged across the compilation's assemblies; null when there is none.</returns>
        public static INamespaceSymbol? Namespace(Compilation compilation, string name)
        {
            INamespaceSymbol? current = compilation.GlobalNamespace;
            foreach (var part in name.Split('.'))
            {
                current = current.GetNamespaceMembers().FirstOrDefault(n => n.Name == part);
                if (current == null)
                {
                    return null;
                }
            }

            return current;
        }

        private static ImmutableArray<ISymbol> ResolveTypeOrMember(Compilation compilation, string reference)
        {
            var parts = reference.Split('.');
            if (SplitArity(parts[parts.Length - 1]) is (var last, AnyArity))
            {
                return EveryArity(compilation, parts, last);
            }

            for (var prefix = parts.Length; prefix >= 1; prefix--)
            {
                var type = compilation.GetTypeByMetadataName(string.Join(".", parts, 0, prefix));
                if (type == null)
                {
                    continue;
                }

                var resolved = Walk(type, parts, prefix);
                if (!resolved.IsEmpty)
                {
                    return resolved;
                }
            }

            return ImmutableArray<ISymbol>.Empty;
        }

        /// <summary>
        /// The types, or a type's generic methods, of a name at every arity, none included, for a
        /// reference whose last part's arity is <c>*</c>, as in <c>System.Action`*</c>.
        /// </summary>
        private static ImmutableArray<ISymbol> EveryArity(Compilation compilation, string[] parts, string name)
        {
            if (parts.Length == 1)
            {
                return compilation.GlobalNamespace.GetTypeMembers(name).CastArray<ISymbol>();
            }

            var container = string.Join(".", parts, 0, parts.Length - 1);
            if (ResolveTypeOrMember(compilation, container).OfType<INamedTypeSymbol>().FirstOrDefault() is { } type)
            {
                return type.GetTypeMembers(name).CastArray<ISymbol>()
                    .AddRange(type.GetMembers(name).OfType<IMethodSymbol>());
            }

            return Namespace(compilation, container)?.GetTypeMembers(name).CastArray<ISymbol>() ?? ImmutableArray<ISymbol>.Empty;
        }

        /// <summary>
        /// A reference as a rules file writes it: <c>Cache&lt;_, _&gt;</c> for <c>Cache`2</c>, and
        /// <c>Cache&lt;string, _&gt;</c> for <c>Cache`2[System.String,_]</c>.
        /// </summary>
        public static string Display(string reference)
        {
            var definition = TypeArguments.Split(reference, out var arguments);
            var parts = definition.Split('.');
            return string.Join(".", parts.Select((part, i) =>
            {
                var (name, arity) = SplitArity(part);
                if (arity == 0)
                {
                    return name;
                }

                var written = i == parts.Length - 1 && arguments != null
                    ? arguments.Select(argument => argument is TypeArguments.Any or TypeArguments.AnyRun ? argument : DisplayTest(argument))
                    : arity == AnyArity ? new[] { TypeArguments.AnyRun } : Enumerable.Repeat(TypeArguments.Any, arity);
                return $"{name}<{string.Join(", ", written)}>";
            }));
        }

        /// <summary>Writes an encoded type test (see <see cref="TypeTest"/>) back in Nosfy's form: "+(A)|#interface" to "any(A)|interface".</summary>
        public static string DisplayTest(string test)
        {
            var alternatives = TypeTest.Split(test, '|');
            if (alternatives.Count > 1)
            {
                return string.Join("|", alternatives.Select(DisplayTest));
            }

            if (test == TypeArguments.Any || test.StartsWith("$", StringComparison.Ordinal))
            {
                return test;
            }

            if (test.StartsWith(TypeTest.KindPrefix, StringComparison.Ordinal))
            {
                return test.Substring(TypeTest.KindPrefix.Length);
            }

            foreach (var (prefix, word) in new[] { (TypeTest.AnyPrefix, "any"), (TypeTest.BasePrefix, "base"), (TypeTest.NotPrefix, "not") })
            {
                if (test.StartsWith(prefix + "(", StringComparison.Ordinal) && test.EndsWith(")", StringComparison.Ordinal))
                {
                    return $"{word}({DisplayTest(test.Substring(prefix.Length + 1, test.Length - prefix.Length - 2))})";
                }
            }

            return Display(test);
        }

        private static ImmutableArray<ISymbol> Walk(INamedTypeSymbol type, string[] parts, int index)
        {
            if (index == parts.Length)
            {
                return ImmutableArray.Create<ISymbol>(type);
            }

            var (name, arity) = SplitArity(parts[index]);
            var nested = type.GetTypeMembers(name, arity).FirstOrDefault();
            if (nested != null)
            {
                return Walk(nested, parts, index + 1);
            }

            if (index == parts.Length - 1)
            {
                return type.GetMembers(name)
                    .Where(m => !(m is IMethodSymbol method) || arity <= 0 || method.Arity == arity)
                    .ToImmutableArray();
            }

            return ImmutableArray<ISymbol>.Empty;
        }

        /// <summary>
        /// Resolves the attribute type <paramref name="reference"/> names, as C# resolves the name in
        /// <c>[X]</c>: X, or X with the "Attribute" suffix.
        /// </summary>
        /// <returns>Every attribute type found. More than one is an ambiguity, as in C#; the example runner reports it.</returns>
        public static ImmutableArray<INamedTypeSymbol> ResolveAttribute(Compilation compilation, string reference)
        {
            if (IsDerivedAttribute(reference))
            {
                reference = reference.Substring(DerivedAttribute.Length);
            }

            var attribute = compilation.GetTypeByMetadataName("System.Attribute");
            return new[] { reference, WithAttributeSuffix(reference) }
                .SelectMany(name => Resolve(compilation, name))
                .OfType<INamedTypeSymbol>()
                .Where(type => attribute != null && InheritsFrom(type, attribute))
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
                .ToImmutableArray();
        }

        /// <summary>Marks an attribute effect's reference written <c>attribute=any(A)</c>, which counts the attributes deriving from A too.</summary>
        public const string DerivedAttribute = "+";

        /// <summary>Whether an attribute effect's reference counts the attributes deriving from its type too.</summary>
        public static bool IsDerivedAttribute(string reference) => reference.StartsWith(DerivedAttribute, StringComparison.Ordinal);

        /// <summary>Whether <paramref name="attribute"/> is <paramref name="target"/>, or with <paramref name="derived"/>, derives from it.</summary>
        public static bool IsAttributeOf(INamedTypeSymbol attribute, INamedTypeSymbol target, bool derived) =>
            derived ? SymbolPredicate.IsOrInherits(attribute, target) : SymbolEqualityComparer.Default.Equals(attribute.OriginalDefinition, target);

        /// <summary>"Contoso.Route" to "Contoso.RouteAttribute"; "Contoso.Tag`1" to "Contoso.TagAttribute`1".</summary>
        private static string WithAttributeSuffix(string reference)
        {
            var tick = reference.LastIndexOf('`');
            var dot = reference.LastIndexOf('.');
            return tick > dot
                ? reference.Substring(0, tick) + "Attribute" + reference.Substring(tick)
                : reference + "Attribute";
        }

        private static bool InheritsFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
        {
            for (var current = type.BaseType; current != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current, baseType))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The arity <see cref="SplitArity"/> gives a part written with <c>..</c> among its type arguments: any.</summary>
        internal const int AnyArity = -1;

        /// <summary>"List`1" to ("List", 1); "Console" to ("Console", 0); "Action`*" to ("Action", <see cref="AnyArity"/>).</summary>
        internal static (string Name, int Arity) SplitArity(string part)
        {
            var tick = part.IndexOf('`');
            return tick < 0 ? (part, 0)
                : part.Substring(tick + 1) == "*" ? (part.Substring(0, tick), AnyArity)
                : (part.Substring(0, tick), int.Parse(part.Substring(tick + 1)));
        }
    }
}
