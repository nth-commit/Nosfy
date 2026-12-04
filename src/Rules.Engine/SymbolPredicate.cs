using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Rules.Engine
{
    /// <summary>
    /// A test over symbols, built by generated code and bound to a compilation once
    /// per compilation. Mirrors the Predicate production of grammar/rules.ebnf.
    /// </summary>
    public abstract class SymbolPredicate
    {
        /// <summary>
        /// `is Name`: a type (and types deriving from or implementing it), or a member
        /// (and its overrides). <paramref name="reference"/> is a dotted name using
        /// metadata arity for generics, e.g. "System.Collections.Generic.List`1".
        /// <paramref name="imports"/> are the rules file's `using` namespaces, searched
        /// when the reference doesn't resolve as written.
        /// </summary>
        public static SymbolPredicate Symbol(string reference, params string[] imports) => new SymbolReferencePredicate(reference, imports);

        public static SymbolPredicate Or(params SymbolPredicate[] operands) => new CombinedPredicate(operands, any: true);

        public static SymbolPredicate And(params SymbolPredicate[] operands) => new CombinedPredicate(operands, any: false);

        public static SymbolPredicate Not(SymbolPredicate operand) => new NotPredicate(operand);

        /// <summary>Resolves names against <paramref name="compilation"/> and returns the test.</summary>
        public abstract Func<ISymbol, bool> Bind(Compilation compilation);

        private sealed class CombinedPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate[] _operands;
            private readonly bool _any;

            public CombinedPredicate(SymbolPredicate[] operands, bool any)
            {
                _operands = operands;
                _any = any;
            }

            public override Func<ISymbol, bool> Bind(Compilation compilation)
            {
                var bound = _operands.Select(o => o.Bind(compilation)).ToArray();
                return _any
                    ? symbol => bound.Any(test => test(symbol))
                    : symbol => bound.All(test => test(symbol));
            }
        }

        private sealed class NotPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate _operand;

            public NotPredicate(SymbolPredicate operand) => _operand = operand;

            public override Func<ISymbol, bool> Bind(Compilation compilation)
            {
                var bound = _operand.Bind(compilation);
                return symbol => !bound(symbol);
            }
        }

        private sealed class SymbolReferencePredicate : SymbolPredicate
        {
            private readonly string _reference;
            private readonly string[] _imports;

            public SymbolReferencePredicate(string reference, string[] imports)
            {
                _reference = reference;
                _imports = imports;
            }

            public override Func<ISymbol, bool> Bind(Compilation compilation)
            {
                var targets = SymbolResolver.Resolve(compilation, _reference, _imports);
                if (targets.IsEmpty)
                {
                    // The referenced library isn't part of this compilation: nothing can use it.
                    return _ => false;
                }

                var types = targets.OfType<INamedTypeSymbol>().ToImmutableArray();
                var members = targets.Where(t => !(t is INamedTypeSymbol)).ToImmutableArray();
                return symbol => Matches(symbol, types, members);
            }

            private static bool Matches(ISymbol symbol, ImmutableArray<INamedTypeSymbol> types, ImmutableArray<ISymbol> members)
            {
                if (symbol is ITypeSymbol type)
                {
                    return !types.IsEmpty && types.Any(t => IsOrInherits(type, t));
                }

                return !members.IsEmpty && members.Any(m => IsOrOverrides(symbol, m));
            }

            private static bool IsOrInherits(ITypeSymbol type, INamedTypeSymbol target)
            {
                for (var current = type; current != null; current = current.BaseType)
                {
                    if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, target))
                    {
                        return true;
                    }
                }

                return target.TypeKind == TypeKind.Interface
                    && type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, target));
            }

            private static bool IsOrOverrides(ISymbol symbol, ISymbol target)
            {
                if (symbol is IMethodSymbol { ReducedFrom: { } unreduced })
                {
                    symbol = unreduced;
                }

                for (var current = symbol; current != null; current = Overridden(current))
                {
                    if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, target))
                    {
                        return true;
                    }
                }

                return false;
            }

            private static ISymbol? Overridden(ISymbol symbol) => symbol switch
            {
                IMethodSymbol method => method.OverriddenMethod,
                IPropertySymbol property => property.OverriddenProperty,
                IEventSymbol @event => @event.OverriddenEvent,
                _ => null,
            };
        }
    }
}
