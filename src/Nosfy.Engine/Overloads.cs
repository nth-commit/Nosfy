using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
{
    /// <summary>
    /// The check that a name with a parameter list, as `System.String.Join(.., char, ..)`, names
    /// an overload. A list that no overload has makes its condition hold for nothing, so a typo
    /// in it would leave a rule silent.
    /// </summary>
    public static class Overloads
    {
        /// <param name="reference">The name in metadata form, as <see cref="SymbolResolver"/> takes it.</param>
        /// <param name="lists">
        /// Parameter lists that one member must all match, each entry a type test as the rules
        /// compiler encodes it, or ".." for any run of parameters.
        /// </param>
        /// <returns>
        /// Whether a member that <paramref name="reference"/> names could match every list. A
        /// parameter whose type holds a type parameter, as `T` in `Add(T)`, matches any entry.
        /// An entry with a scanning typeset or a type variable matches any one parameter.
        /// </returns>
        public static bool CanMatch(Compilation compilation, string reference, IReadOnlyList<string[]> lists)
        {
            var binding = new SymbolPredicate.Binding(compilation);
            return SymbolResolver.Resolve(compilation, reference).Any(symbol => SymbolPredicate.ParametersCanMatch(binding, symbol, lists));
        }

        /// <summary>The parameter lists of the members a name could mean, as a message lists them: "(char, params string?[])", "&lt;T&gt;(string?, IEnumerable&lt;T&gt;)".</summary>
        public static IEnumerable<string> Described(Compilation compilation, string reference) =>
            SymbolResolver.Resolve(compilation, reference)
                .Select(symbol => symbol switch
                {
                    IMethodSymbol method => (method.Arity > 0 ? "<" + string.Join(", ", method.TypeParameters.Select(t => t.Name)) + ">" : "") + List(method.Parameters),
                    IPropertySymbol { IsIndexer: true } indexer => List(indexer.Parameters).Replace('(', '[').Replace(')', ']'),
                    _ => null,
                })
                .Where(list => list != null)
                .Select(list => list!)
                .Distinct();

        private static string List(System.Collections.Immutable.ImmutableArray<IParameterSymbol> parameters) =>
            "(" + string.Join(", ", parameters.Select(p => (p.IsParams ? "params " : "") + p.Type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat))) + ")";
    }
}
