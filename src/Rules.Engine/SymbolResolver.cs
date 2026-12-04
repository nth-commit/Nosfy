using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Rules.Engine
{
    /// <summary>
    /// Resolves a dotted symbol reference the way a C# cref resolves: the longest
    /// prefix that names a type, then nested types or a member of that type.
    /// </summary>
    public static class SymbolResolver
    {
        /// <returns>The type, or every overload of the member; empty when nothing matches.</returns>
        public static ImmutableArray<ISymbol> Resolve(Compilation compilation, string reference)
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

        private static (string Name, int Arity) SplitArity(string part)
        {
            var tick = part.IndexOf('`');
            return tick < 0 ? (part, 0) : (part.Substring(0, tick), int.Parse(part.Substring(tick + 1)));
        }
    }
}
