using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;
using Kind = Nosfy.Compiler.Language.NosfyGrammar.Kind;
using Node = Nosfy.Compiler.Language.NosfyGrammar.Node;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds a file's selectors. Each binds on its own, the first time a condition refers to it,
    /// or when the file reads it. A selector that refers to itself, through others or not, is an
    /// error at the reference that closes the loop.
    /// </summary>
    internal sealed class SelectorBinder : SectionBinder
    {
        public SelectorBinder(BindSession session)
            : base(session)
        {
        }

        private SelectorFacts Facts => Session.Facts.Selectors;

        /// <summary>The selector or typeset with the name; null for none.</summary>
        private Node? Named(string name) =>
            Facts.ByName.TryGetValue(name, out var selector) ? selector
            : Facts.Typesets.TryGetValue(name, out var typeset) ? typeset
            : null;

        /// <summary>The binding unit of a selector or a typeset.</summary>
        private static NosfyCompiler.BindingUnit Unit(Node node)
        {
            if (node.Kind == Kind.Selector)
            {
                return new NosfyGrammar.SelectorSyntax(node);
            }

            return new NosfyGrammar.TypesetSyntax(node);
        }

        /// <summary>
        /// Whether a selector or a typeset has the name. Refers to it: it binds now if nothing has,
        /// or, when it is binding, the reference closes a loop, which is an error at the reference.
        /// </summary>
        public (bool Exists, Problem? Loop) Refer(NosfyGrammar.IdentifierToken reference)
        {
            if (Named(reference.Text) is not { } named)
            {
                return (false, null);
            }

            var binding = Session.Binding;
            var unit = Unit(named);
            if (binding.IsEvaluating(unit))
            {
                var path = binding.Evaluating;
                var loop = path.Skip(IndexOf(path, named)).Select(u => Facts.Names[u.Node]).ToList();
                if (named.Kind == Kind.Typeset)
                {
                    // The loop's own typesets, after the one that refers to itself: "'Stored' refers to itself through 'Entity'".
                    var through = loop.Skip(1).ToList();
                    return (true, Error(reference.Span, through.Count == 0
                        ? $"'{reference.Text}' refers to itself; a typeset can't contain itself"
                        : $"'{reference.Text}' refers to itself through {string.Join(" and ", through.Select(t => $"'{t}'"))}; a typeset can't contain itself"));
                }

                return (true, Error(reference.Span, $"Selector '{reference.Text}' refers to itself: {string.Join(" -> ", loop.Append(reference.Text))}"));
            }

            // The reference's span lets an editor go from the name to the selector or typeset.
            binding.Read<BoundPredicate>(unit, reference.Span);
            return (true, null);
        }

        /// <summary>
        /// A selector's or a typeset's condition, binding it if nothing has; null for one that
        /// failed, is binding, or doesn't exist.
        /// </summary>
        public BoundPredicate? ConditionOf(string name) =>
            Named(name) is { } named && !Session.Binding.IsEvaluating(Unit(named)) && Session.Binding.Read<BoundPredicate>(Unit(named)).TryGet(out var condition)
                ? condition
                : (BoundPredicate?)null;

        /// <summary>
        /// The bound selectors and typesets, each after those it refers to, so generated code can
        /// initialize them in order: the order they finished binding in.
        /// </summary>
        public ImmutableArray<BoundSelector> Ordered() =>
            Session.Binding.Evaluated
                .Where(unit => Facts.Names.ContainsKey(unit.Node))
                .Select(unit => (Name: Facts.Names[unit.Node], Typeset: unit.Node.Kind == Kind.Typeset, Condition: Session.Binding.Read<BoundPredicate>(unit)))
                .Where(selector => selector.Condition.HasValue)
                .Select(selector => new BoundSelector(selector.Name, selector.Condition.Value, selector.Typeset))
                .ToImmutableArray();

        /// <summary>
        /// A selector's test: the filters after its '=', or the lines of filters indented under it
        /// before its examples. A type variable can't stand in a selector yet.
        /// </summary>
        public Bound<BoundPredicate> Bind(NosfyGrammar.SelectorSyntax selector)
        {
            var test = selector.OneLine
                ? selector.Filters is { } filters && !Failed(selector.Node) ? Conditions.BindFilterLines(new FilterLine?[] { new FilterLine(filters) }, CustomPlace.Selector) : Bound<BoundPredicate>.Failed
                : Conditions.BindFilterLines(selector.FilterLines.Select(l => l is { Filters: { } f } ? new FilterLine(f) : (FilterLine?)null).ToList(), CustomPlace.Selector);
            if (test.HasValue && Conditions.TypeKeyProblems(test.Value) is { Count: > 0 } typeKeys)
            {
                test = Fail<BoundPredicate>(test.Problems.Concat(typeKeys));
            }

            test = test
                .After(CheckSelectorLines(selector))
                .Unless(TypeVariables.NotHere(TypeVariables.In(selector.Node), "A type variable in a selector").ToList());
            return test.HasValue && OnlyListsTypes(selector) is { } listed ? test.With(listed) : test;
        }

        /// <summary>
        /// A warning for a selector whose only filter is an `is=` of types, as in
        /// `selector DataAccess = is=any(System.Data.IDbConnection)`, which a typeset names: a test
        /// of types belongs in a typeset, and a selector holds filters. A value counts as types when
        /// each of its alternatives can only be a type: `any(…)`, `base(…)`, a name with type
        /// arguments, a C# type keyword or a typeset. A kind such as `class`, or a dotted name,
        /// which may name a namespace or a member, isn't a list of types.
        /// </summary>
        private Problem? OnlyListsTypes(NosfyGrammar.SelectorSyntax selector)
        {
            var lines = selector.OneLine
                ? new[] { selector.Filters }
                : selector.FilterLines.Select(line => line?.Filters).ToArray();
            var chains = lines.SelectMany(line => line?.FilterChains ?? (IReadOnlyList<NosfyGrammar.FilterChainSyntax>)System.Array.Empty<NosfyGrammar.FilterChainSyntax>()).ToList();
            if (selector.Identifier is not { } name || chains.Count != 1 || chains[0].Filters.Count != 1
                || chains[0].Filters[0].Choice?.Value is not NosfyGrammar.IsFilterFilterSyntax { SymbolTest: { } test }
                || !test.SymbolAlts.All(NamesTypes))
            {
                return null;
            }

            return Warning(NosfyDiagnostics.SelectorOfTypes, name.Span, $"'{name.Text}' only lists types; declare it as 'typeset {name.Text} = {EffectBinder.Written(test.Node).TrimStart('|')}'");
        }

        /// <summary>Whether an alternative of a value can only be a type.</summary>
        private bool NamesTypes(NosfyGrammar.SymbolAltSyntax alt) => alt.Choice?.Value switch
        {
            NosfyGrammar.AnySymbolSymbolAltSyntax { SymbolTest: not null } or NosfyGrammar.BaseSymbolSymbolAltSyntax => true,
            NosfyGrammar.NameTestSyntax { Parameters: null, Pattern: { HasWildcards: false } pattern } =>
                pattern.PatternParts[pattern.PatternParts.Count - 1].Choice is NosfyGrammar.NamePartSyntax { GenericSuffix: not null }
                || (pattern.PatternParts.Count == 1 && pattern.ToString() is var single
                    && (ReferenceBinder.CSharpTypeNames.ContainsKey(single) || Facts.IsTypeset(single, Session.Facts.Aliases))),
            _ => false,
        };

        private static int IndexOf(IReadOnlyList<BindingUnit> path, Node node)
        {
            for (var i = 0; i < path.Count; i++)
            {
                if (path[i].Node == node)
                {
                    return i;
                }
            }

            return 0;
        }

        // Selector ::= 'selector' Identifier ( '=' Filters SelectorBlock? | SelectorBlock )
        /// <summary>
        /// The order of a selector's lines: its filters, then its examples. A selector needs a
        /// filter, and one written after '=' has only examples under it.
        /// </summary>
        private static IReadOnlyList<Problem> CheckSelectorLines(NosfyGrammar.SelectorSyntax selector)
        {
            var problems = new List<Problem>();
            var examples = 0;
            foreach (var child in selector.SelectorBlock?.Node.Children.OfType<Node>() ?? Enumerable.Empty<Node>())
            {
                var (inner, misplaced) = Unwrap(child);
                if (inner.Kind == Kind.SelectorItem)
                {
                    inner = inner.Children.OfType<Node>().First();
                }

                switch (inner.Kind)
                {
                    case Kind.FilterLine when misplaced == null && inner.ErrorAtEnd() == null:
                        if (selector.OneLine)
                        {
                            problems.Add(SyntaxError(FirstToken(inner).Span, "A selector written with '=' has its filters on that line, and only examples under it; to write its filters on lines of their own, leave out the '=' and indent them under the selector's name"));
                        }
                        else if (examples > 0 && !Failed(inner))
                        {
                            problems.Add(SyntaxError(FirstToken(inner).Span, "A selector's filters come before its examples"));
                        }

                        break;
                    case Kind.Example when misplaced == null && inner.ErrorAtEnd() == null:
                        examples++;
                        break;
                }
            }

            if (!selector.OneLine && selector.FilterLines.Count == 0 && !problems.HasSyntaxErrors() && !Failed(selector.Node))
            {
                problems.Add(SyntaxError(new TextSpan(selector.TestsStart, 0), "Expected '=' and a filter, as in 'selector Handler = is=class', or lines of filters indented under the selector"));
            }

            return problems;
        }
    }
}
