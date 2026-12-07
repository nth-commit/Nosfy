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
        /// <returns>The type, every overload of the member, or the namespace; empty when nothing matches.</returns>
        public static ImmutableArray<ISymbol> Resolve(Compilation compilation, string reference)
        {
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

        /// <summary>A reference as a rules file writes it: <c>Cache&lt;,&gt;</c> for <c>Cache`2</c>.</summary>
        public static string Display(string reference) => string.Join(".", reference.Split('.').Select(part =>
        {
            var (name, arity) = SplitArity(part);
            return arity == 0 ? name : $"{name}<{new string(',', arity - 1)}>";
        }));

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
                    .Where(m => !(m is IMethodSymbol method) || arity == 0 || method.Arity == arity)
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
            var attribute = compilation.GetTypeByMetadataName("System.Attribute");
            return new[] { reference, WithAttributeSuffix(reference) }
                .SelectMany(name => Resolve(compilation, name))
                .OfType<INamedTypeSymbol>()
                .Where(type => attribute != null && InheritsFrom(type, attribute))
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
                .ToImmutableArray();
        }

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

        /// <summary>"List`1" to ("List", 1); "Console" to ("Console", 0).</summary>
        internal static (string Name, int Arity) SplitArity(string part)
        {
            var tick = part.IndexOf('`');
            return tick < 0 ? (part, 0) : (part.Substring(0, tick), int.Parse(part.Substring(tick + 1)));
        }
    }
}
