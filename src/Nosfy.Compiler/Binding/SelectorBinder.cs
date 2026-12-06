using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;
using Problem = Nosfy.Compiler.Language.NosfyGrammar.Problem;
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

        private ImmutableDictionary<string, Node> ByName => Session.Facts.Selectors.ByName;

        /// <summary>
        /// Whether a selector has the name. Refers to it: it binds now if nothing has, or, when it
        /// is binding, the reference closes a loop, which is an error at the reference.
        /// </summary>
        public (bool Exists, Problem? Loop) Refer(NosfyGrammar.IdentifierToken reference)
        {
            if (!ByName.TryGetValue(reference.Text, out var selector))
            {
                return (false, null);
            }

            var binding = Session.Binding;
            if (binding.IsEvaluating(selector))
            {
                var path = binding.Evaluating;
                var loop = path.Skip(IndexOf(path, selector)).Select(n => new NosfyGrammar.SelectorSyntax(n).Identifier!.Text).Append(reference.Text);
                return (true, Error(reference.Span, $"Selector '{reference.Text}' refers to itself: {string.Join(" -> ", loop)}"));
            }

            // The reference's span lets an editor go from the name to the selector.
            binding.Read<BoundPredicate>(selector, reference.Span);
            return (true, null);
        }

        /// <summary>A selector's condition, binding it if nothing has; null for one that failed, is binding, or doesn't exist.</summary>
        public BoundPredicate? ConditionOf(string name) =>
            ByName.TryGetValue(name, out var selector) && !Session.Binding.IsEvaluating(selector) && Session.Binding.Read<BoundPredicate>(selector).TryGet(out var condition)
                ? condition
                : (BoundPredicate?)null;

        /// <summary>
        /// The bound selectors, each after the selectors it refers to, so generated code can
        /// initialize them in order: the order they finished binding in.
        /// </summary>
        public ImmutableArray<BoundSelector> Ordered() =>
            Session.Binding.Evaluated
                .Where(Session.Facts.Selectors.Names.ContainsKey)
                .Select(node => (Name: Session.Facts.Selectors.Names[node], Condition: Session.Binding.Read<BoundPredicate>(node)))
                .Where(selector => selector.Condition.HasValue)
                .Select(selector => new BoundSelector(selector.Name, selector.Condition.Value))
                .ToImmutableArray();

        /// <summary>A selector's lines, then its condition.</summary>
        public NosfyGrammar.Bound<BoundPredicate> Bind(NosfyGrammar.SelectorSyntax selector) =>
            Conditions.BindConditions(ConditionBinder.Segments(selector.ConditionLines), 0, ConditionContext.Symbol).After(CheckSelectorLines(selector));

        private static int IndexOf(IReadOnlyList<Node> path, Node node)
        {
            for (var i = 0; i < path.Count; i++)
            {
                if (path[i] == node)
                {
                    return i;
                }
            }

            return 0;
        }

        // Selector ::= 'selector' Identifier ( Line SelectorBlock? | SelectorBlock )
        /// <summary>
        /// The order of a selector's lines: its conditions, then its examples. A selector needs
        /// a condition. Each dropped <c>at</c> in the conditions that parsed is an error too.
        /// </summary>
        private static IReadOnlyList<Problem> CheckSelectorLines(NosfyGrammar.SelectorSyntax selector)
        {
            var problems = new List<Problem>();
            var header = selector.Identifier == null ? HeaderError(selector.Node) : null;
            var first = selector.Node.Children.OfType<Node>().TakeWhile(c => c.Kind != Kind.SelectorBlock).ToList();
            if (first.FirstOrDefault(c => c.Kind == Kind.Line) is { } line && !first.Any(c => c.Kind == Kind.Error && c != header))
            {
                problems.AddRange(ConditionBinder.DroppedAtErrors(line));
            }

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
                    case Kind.Line when misplaced == null && inner.ErrorAtEnd() == null:
                        problems.AddRange(ConditionBinder.DroppedAtErrors(inner));
                        if (examples > 0 && !Failed(inner))
                        {
                            problems.Add(SyntaxError(FirstToken(inner).Span, "A selector's conditions come before its examples"));
                        }

                        break;
                    case Kind.Example when misplaced == null && inner.ErrorAtEnd() == null:
                        examples++;
                        break;
                }
            }

            if (selector.ConditionLines.Count == 0 && !problems.HasSyntaxErrors() && !Failed(selector.Node))
            {
                problems.Add(SyntaxError(new TextSpan(selector.ConditionsStart, 0), "Expected at least one condition before the examples"));
            }

            return problems;
        }
    }
}
