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
            if (binding.IsEvaluating(new NosfyGrammar.SelectorSyntax(selector)))
            {
                var path = binding.Evaluating;
                var loop = path.Skip(IndexOf(path, selector)).Select(unit => new NosfyGrammar.SelectorSyntax(unit.Node).Identifier!.Text).Append(reference.Text);
                return (true, Error(reference.Span, $"Selector '{reference.Text}' refers to itself: {string.Join(" -> ", loop)}"));
            }

            // The reference's span lets an editor go from the name to the selector.
            binding.Read<BoundPredicate>(new NosfyGrammar.SelectorSyntax(selector), reference.Span);
            return (true, null);
        }

        /// <summary>A selector's condition, binding it if nothing has; null for one that failed, is binding, or doesn't exist.</summary>
        public BoundPredicate? ConditionOf(string name) =>
            ByName.TryGetValue(name, out var selector) && !Session.Binding.IsEvaluating(new NosfyGrammar.SelectorSyntax(selector)) && Session.Binding.Read<BoundPredicate>(new NosfyGrammar.SelectorSyntax(selector)).TryGet(out var condition)
                ? condition
                : (BoundPredicate?)null;

        /// <summary>
        /// The bound selectors, each after the selectors it refers to, so generated code can
        /// initialize them in order: the order they finished binding in.
        /// </summary>
        public ImmutableArray<BoundSelector> Ordered() =>
            Session.Binding.Evaluated
                .Where(unit => Session.Facts.Selectors.Names.ContainsKey(unit.Node))
                .Select(unit => (Name: Session.Facts.Selectors.Names[unit.Node], Condition: Session.Binding.Read<BoundPredicate>(unit)))
                .Where(selector => selector.Condition.HasValue)
                .Select(selector => new BoundSelector(selector.Name, selector.Condition.Value))
                .ToImmutableArray();

        /// <summary>
        /// A selector's test: the tests after its '=', or the lines indented under it before its
        /// examples. A type variable can't stand in a selector yet.
        /// </summary>
        public Bound<BoundPredicate> Bind(NosfyGrammar.SelectorSyntax selector)
        {
            var test = selector.OneLine
                ? selector.Tests is { } tests && !Failed(selector.Node) ? Conditions.BindTests(tests, ConditionContext.Symbol) : Bound<BoundPredicate>.Failed
                : Conditions.BindLines(selector.TestLines, ConditionContext.Symbol);
            return test
                .After(CheckSelectorLines(selector))
                .Unless(TypeVariables.NotHere(TypeVariables.In(selector.Node), "A type variable in a selector").ToList());
        }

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

        // Selector ::= 'selector' Identifier ( '=' Tests SelectorBlock? | SelectorBlock )
        /// <summary>
        /// The order of a selector's lines: its tests, then its examples. A selector needs a test,
        /// and one written after '=' has only examples under it.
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
                    case Kind.Line when misplaced == null && inner.ErrorAtEnd() == null:
                        if (selector.OneLine)
                        {
                            problems.Add(SyntaxError(FirstToken(inner).Span, "A selector written with '=' has its test on that line, and only examples under it; to write its tests on lines of their own, leave out the '=' and indent them under the selector's name"));
                        }
                        else if (examples > 0 && !Failed(inner))
                        {
                            problems.Add(SyntaxError(FirstToken(inner).Span, "A selector's tests come before its examples"));
                        }

                        break;
                    case Kind.Example when misplaced == null && inner.ErrorAtEnd() == null:
                        examples++;
                        break;
                }
            }

            if (!selector.OneLine && selector.TestLines.Count == 0 && !problems.HasSyntaxErrors() && !Failed(selector.Node))
            {
                problems.Add(SyntaxError(new TextSpan(selector.TestsStart, 0), "Expected '=' and a test, or at least one test on the lines indented under the selector"));
            }

            return problems;
        }
    }
}
