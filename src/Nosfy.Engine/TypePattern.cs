using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
{
    /// <summary>
    /// A type a rules file writes in a parameter list or a type argument list: one type, matched by
    /// identity; a generic definition, which matches each of its constructions; or a definition
    /// with type arguments, as in <c>List&lt;int&gt;</c> or <c>IHandler&lt;Command, _&gt;</c>.
    /// </summary>
    internal sealed class TypePattern
    {
        private readonly ITypeSymbol _type;
        private readonly TypeArguments? _arguments;

        private TypePattern(ITypeSymbol type, TypeArguments? arguments)
        {
            _type = type;
            _arguments = arguments;
        }

        /// <returns>A pattern for each type <paramref name="reference"/> names; empty when it or one of its type arguments names none.</returns>
        public static ImmutableArray<TypePattern> Resolve(Compilation compilation, string reference)
        {
            var definition = TypeArguments.Split(reference, out var arguments);
            if (!TypeArguments.TryResolve(compilation, arguments, out var resolved))
            {
                return ImmutableArray<TypePattern>.Empty;
            }

            return SymbolResolver.Resolve(compilation, definition)
                .OfType<ITypeSymbol>()
                .Select(type => new TypePattern(type, resolved))
                .ToImmutableArray();
        }

        public bool Matches(ITypeSymbol type)
        {
            if (_arguments != null)
            {
                return SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, _type) && _arguments.Match(type);
            }

            if (_type is INamedTypeSymbol { IsGenericType: true } definition && SymbolEqualityComparer.Default.Equals(definition, definition.OriginalDefinition))
            {
                return SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, definition);
            }

            // The default comparer ignores nullable annotations, so string? is string.
            return SymbolEqualityComparer.Default.Equals(type, _type);
        }
    }

    /// <summary>
    /// The type arguments a rules file writes after a name's last part, as in
    /// <c>IHandler&lt;Command, _&gt;</c>. A reference carries them in brackets after the
    /// definition's metadata name, <c>Contoso.IHandler`2[Contoso.Command,_]</c>, with <c>_</c> for
    /// any type.
    /// </summary>
    internal sealed class TypeArguments
    {
        public const string Any = "_";

        /// <summary>Each argument's alternatives; null for <c>_</c>.</summary>
        private readonly ImmutableArray<TypePattern>?[] _arguments;

        private TypeArguments(ImmutableArray<TypePattern>?[] arguments) => _arguments = arguments;

        /// <summary>
        /// Splits <paramref name="reference"/> into its definition's metadata name and its type
        /// arguments' references; <paramref name="arguments"/> is null when it has none.
        /// </summary>
        public static string Split(string reference, out string[]? arguments)
        {
            var open = reference.IndexOf('[');
            if (open < 0 || reference[reference.Length - 1] != ']')
            {
                arguments = null;
                return reference;
            }

            var parts = new List<string>();
            var depth = 0;
            var start = open + 1;
            for (var i = start; i < reference.Length - 1; i++)
            {
                switch (reference[i])
                {
                    case '[':
                        depth++;
                        break;
                    case ']':
                        depth--;
                        break;
                    case ',' when depth == 0:
                        parts.Add(reference.Substring(start, i - start));
                        start = i + 1;
                        break;
                }
            }

            parts.Add(reference.Substring(start, reference.Length - 1 - start));
            arguments = parts.ToArray();
            return reference.Substring(0, open);
        }

        /// <returns>
        /// False when an argument names no type, so nothing can match. <paramref name="resolved"/>
        /// is null when <paramref name="references"/> is.
        /// </returns>
        public static bool TryResolve(Compilation compilation, string[]? references, out TypeArguments? resolved)
        {
            resolved = null;
            if (references == null)
            {
                return true;
            }

            var arguments = new ImmutableArray<TypePattern>?[references.Length];
            for (var i = 0; i < references.Length; i++)
            {
                if (references[i] == Any)
                {
                    continue;
                }

                var alternatives = TypePattern.Resolve(compilation, references[i]);
                if (alternatives.IsEmpty)
                {
                    return false;
                }

                arguments[i] = alternatives;
            }

            resolved = new TypeArguments(arguments);
            return true;
        }

        /// <summary>Whether <paramref name="type"/> is a construction whose type arguments match.</summary>
        public bool Match(ITypeSymbol type) => type is INamedTypeSymbol named && Match(named.TypeArguments);

        public bool Match(ImmutableArray<ITypeSymbol> types)
        {
            if (types.Length != _arguments.Length)
            {
                return false;
            }

            for (var i = 0; i < types.Length; i++)
            {
                if (_arguments[i] is { } alternatives && !MatchesAny(alternatives, types[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool MatchesAny(ImmutableArray<TypePattern> alternatives, ITypeSymbol type)
        {
            foreach (var alternative in alternatives)
            {
                if (alternative.Matches(type))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
