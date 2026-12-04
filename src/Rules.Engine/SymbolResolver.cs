using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Rules.Engine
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

        /// <summary>
        /// Resolves <paramref name="reference"/> as written, or else through the namespaces a
        /// rules file imports. An import brings in its namespace's types, as a C# using
        /// directive does, so <c>DbContext</c> under <c>using Microsoft.EntityFrameworkCore</c>
        /// resolves to <c>Microsoft.EntityFrameworkCore.DbContext</c>.
        /// </summary>
        /// <returns>
        /// What the first successful step finds: the reference as written, or else every
        /// import that resolves it. More than one import is an ambiguity; the example runner
        /// reports it, and the analyzer matches all of them.
        /// </returns>
        public static ImmutableArray<ISymbol> Resolve(Compilation compilation, string reference, IReadOnlyList<string> imports)
        {
            var direct = Resolve(compilation, reference);
            if (!direct.IsEmpty || imports.Count == 0)
            {
                return direct;
            }

            return imports
                .SelectMany(import => ResolveImported(compilation, import, reference))
                .Distinct(SymbolEqualityComparer.Default)
                .ToImmutableArray()!;
        }

        /// <summary>
        /// Resolves <paramref name="reference"/> through one imported namespace: its first part
        /// must be a type in <paramref name="import"/>, since an import brings in types but not
        /// nested namespaces.
        /// </summary>
        public static ImmutableArray<ISymbol> ResolveImported(Compilation compilation, string import, string reference)
        {
            var parts = reference.Split('.');
            var type = compilation.GetTypeByMetadataName(import + "." + parts[0]);
            return type == null ? ImmutableArray<ISymbol>.Empty : Walk(type, parts, 1);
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
                    .Where(m => !(m is IMethodSymbol method) || arity == 0 || method.Arity == arity)
                    .ToImmutableArray();
            }

            return ImmutableArray<ISymbol>.Empty;
        }

        /// <summary>
        /// Resolves the attribute type <paramref name="reference"/> names, as C# resolves the name in
        /// <c>[X]</c>: X, or X with the "Attribute" suffix, as written or through
        /// <paramref name="imports"/>.
        /// </summary>
        /// <returns>Every attribute type found. More than one is an ambiguity, as in C#; the example runner reports it.</returns>
        public static ImmutableArray<INamedTypeSymbol> ResolveAttribute(Compilation compilation, string reference, IReadOnlyList<string> imports)
        {
            var attribute = compilation.GetTypeByMetadataName("System.Attribute");
            return new[] { reference, WithAttributeSuffix(reference) }
                .SelectMany(name => Resolve(compilation, name, imports))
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
