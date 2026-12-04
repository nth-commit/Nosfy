using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Rules.Compiler.Tests.Grammar
{
    /// <summary>
    /// Two options of one choice that can start with the same tokens, so a parser that
    /// looks that far ahead can't tell which to take.
    /// </summary>
    /// <param name="Choice">The production, and the part of it that chooses when the choice is nested.</param>
    /// <param name="First">An option, as the grammar writes it.</param>
    /// <param name="Second">Another option, or "what follows" when the choice is whether to take an optional or repeated part.</param>
    /// <param name="Shared">Token sequences both options can start with.</param>
    public sealed record LookaheadConflict(string Choice, string First, string Second, ImmutableArray<string> Shared)
    {
        public override string ToString() => $"{Choice}: {First} | {Second}: both start {string.Join(", ", Shared)}";
    }

    /// <summary>
    /// Strong LL(k) analysis of the syntactic productions: for every choice in the grammar,
    /// whether the next k tokens tell its options apart. Alternatives, optional parts and
    /// repetitions are choices. A grammar with no conflicts at k can be parsed by a
    /// predictive parser that looks k tokens ahead and never backtracks.
    /// </summary>
    public static class Lookahead
    {
        private const string EndOfFile = "end of file";

        /// <summary>One way through a choice: what it is called, and the symbols it reads.</summary>
        private sealed record Option(string Label, ImmutableArray<string> Symbols);

        /// <summary>A plain BNF rule: one production, or one choice nested in it.</summary>
        private sealed record Rule(string Choice, ImmutableArray<Option> Options);

        /// <param name="productions">Every production of the grammar.</param>
        /// <param name="start">The production a file is.</param>
        /// <param name="syntactic">The productions to analyse: those reachable from <paramref name="start"/>.</param>
        /// <param name="terminals">Lexical productions the syntactic ones refer to, and the token each stands for.</param>
        /// <param name="k">How many tokens a parser may look ahead.</param>
        public static ImmutableArray<LookaheadConflict> Conflicts(
            IReadOnlyDictionary<string, GrammarNode> productions,
            string start,
            IEnumerable<string> syntactic,
            IReadOnlyDictionary<string, string> terminals,
            int k)
        {
            var rules = Desugar(productions, syntactic.Where(productions.ContainsKey).OrderBy(n => n, StringComparer.Ordinal), terminals);
            var first = First(rules, k);
            var follow = Follow(rules, first, start, k);

            var conflicts = ImmutableArray.CreateBuilder<LookaheadConflict>();
            foreach (var (name, rule) in rules)
            {
                var lookahead = rule.Options
                    .Select(o => Concat(FirstOf(o.Symbols, first, k), follow[name], k))
                    .ToList();
                for (var i = 0; i < rule.Options.Length; i++)
                {
                    for (var j = i + 1; j < rule.Options.Length; j++)
                    {
                        var shared = lookahead[i].Intersect(lookahead[j])
                            .OrderBy(s => s, StringComparer.Ordinal)
                            .Select(s => string.Join(" ", s.Split(Separator)))
                            .ToImmutableArray();
                        if (shared.Length > 0)
                        {
                            conflicts.Add(new LookaheadConflict(rule.Choice, rule.Options[i].Label, rule.Options[j].Label, shared));
                        }
                    }
                }
            }

            return conflicts.ToImmutable();
        }

        // ------------------------------------------------------------ EBNF to BNF

        /// <summary>
        /// Turns each production into BNF rules. A nested alternative, an optional part and a
        /// repetition each become a rule of their own, named after the production with a '#'
        /// and a number, so every choice is a rule with two or more options.
        /// </summary>
        private static IReadOnlyList<KeyValuePair<string, Rule>> Desugar(
            IReadOnlyDictionary<string, GrammarNode> productions,
            IEnumerable<string> names,
            IReadOnlyDictionary<string, string> terminals)
        {
            var rules = new List<KeyValuePair<string, Rule>>();
            foreach (var production in names)
            {
                var fresh = 0;

                ImmutableArray<string> Symbols(GrammarNode node)
                {
                    switch (node)
                    {
                        case Sequence s:
                            return s.Items.SelectMany(i => Symbols(i)).ToImmutableArray();
                        case Literal l:
                            return ImmutableArray.Create(Render(l));
                        case Reference r:
                            return ImmutableArray.Create(terminals.TryGetValue(r.Name, out var token) ? token : r.Name);
                        case Alternatives a:
                            return ImmutableArray.Create(Add(
                                $"{production}, in {Render(a)}",
                                a.Options.Select(o => new Option(Render(o), Symbols(o)))));
                        case Optional o:
                            return ImmutableArray.Create(Add(
                                $"{production}, at {Render(o)}",
                                new[] { new Option(Render(o.Item), Symbols(o.Item)), new Option("what follows", ImmutableArray<string>.Empty) }));
                        case Repeat r:
                        {
                            var item = Symbols(r.Item);
                            var name = $"{production}#{++fresh}";
                            rules.Add(new(name, new Rule(
                                $"{production}, at {Render(r)}",
                                ImmutableArray.Create(new Option(Render(r.Item), item.Add(name)), new Option("what follows", ImmutableArray<string>.Empty)))));
                            return r.AtLeastOnce ? item.Add(name) : ImmutableArray.Create(name);
                        }

                        case CharacterClass c:
                            throw new GrammarException($"character class {c.Text} in a syntactic production");
                    }

                    throw new InvalidOperationException();
                }

                string Add(string choice, IEnumerable<Option> options)
                {
                    var name = $"{production}#{++fresh}";
                    rules.Add(new(name, new Rule(choice, options.ToImmutableArray())));
                    return name;
                }

                var body = productions[production];
                var top = body.Value is Alternatives alternatives
                    ? alternatives.Options.Select(o => new Option(Render(o), Symbols(o))).ToImmutableArray()
                    : ImmutableArray.Create(new Option(Render(body), Symbols(body)));
                rules.Add(new(production, new Rule(production, top)));
            }

            return rules;
        }

        // ------------------------------------------------------------ FIRST and FOLLOW

        // A token sequence is its tokens joined by Separator; the empty string is no tokens.
        private const char Separator = '\u0001';

        private static int Length(string sequence) => sequence.Length == 0 ? 0 : sequence.Count(c => c == Separator) + 1;

        private static string Prefix(string sequence, int k) =>
            string.Join(Separator, sequence.Split(Separator).Take(k));

        /// <summary>Each sequence of <paramref name="a"/> followed by each of <paramref name="b"/>, cut to k tokens.</summary>
        private static HashSet<string> Concat(IEnumerable<string> a, IReadOnlyCollection<string> b, int k)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var x in a)
            {
                if (Length(x) >= k)
                {
                    result.Add(x);
                    continue;
                }

                foreach (var y in b)
                {
                    result.Add(x.Length == 0 ? y : y.Length == 0 ? x : Prefix(x + Separator + y, k));
                }
            }

            return result;
        }

        private static HashSet<string> FirstOf(IEnumerable<string> symbols, IReadOnlyDictionary<string, HashSet<string>> first, int k)
        {
            var result = new HashSet<string>(StringComparer.Ordinal) { "" };
            foreach (var symbol in symbols)
            {
                var next = first.TryGetValue(symbol, out var set) ? set : new HashSet<string>(StringComparer.Ordinal) { symbol };
                result = Concat(result, next, k);
            }

            return result;
        }

        /// <summary>The first k tokens of everything each rule can read.</summary>
        private static Dictionary<string, HashSet<string>> First(IReadOnlyList<KeyValuePair<string, Rule>> rules, int k)
        {
            var first = rules.ToDictionary(r => r.Key, _ => new HashSet<string>(StringComparer.Ordinal));
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var (name, rule) in rules)
                {
                    foreach (var option in rule.Options)
                    {
                        foreach (var sequence in FirstOf(option.Symbols, first, k))
                        {
                            changed |= first[name].Add(sequence);
                        }
                    }
                }
            }

            return first;
        }

        /// <summary>The first k tokens that can come after each rule.</summary>
        private static Dictionary<string, HashSet<string>> Follow(
            IReadOnlyList<KeyValuePair<string, Rule>> rules,
            IReadOnlyDictionary<string, HashSet<string>> first,
            string start,
            int k)
        {
            var follow = rules.ToDictionary(r => r.Key, _ => new HashSet<string>(StringComparer.Ordinal));
            follow[start].Add(EndOfFile);
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var (name, rule) in rules)
                {
                    foreach (var option in rule.Options)
                    {
                        for (var i = 0; i < option.Symbols.Length; i++)
                        {
                            if (!follow.TryGetValue(option.Symbols[i], out var after))
                            {
                                continue;
                            }

                            foreach (var sequence in Concat(FirstOf(option.Symbols.Skip(i + 1), first, k), follow[name], k))
                            {
                                changed |= after.Add(sequence);
                            }
                        }
                    }
                }
            }

            return follow;
        }

        // ------------------------------------------------------------ rendering

        /// <summary>The node as the grammar writes it, with parentheses only where they are needed.</summary>
        private static string Render(GrammarNode node) => Render(node, 0);

        private static string Render(GrammarNode node, int context)
        {
            // Binding strength: alternatives 0, sequence 1, everything else 2.
            var (text, strength) = node switch
            {
                Alternatives a => (string.Join(" | ", a.Options.Select(o => Render(o, 1))), 0),
                Sequence { Items.Length: 1 } s => (Render(s.Items[0], context), 3),
                Sequence s => (string.Join(" ", s.Items.Select(i => Render(i, 2))), 1),
                Optional o => (Render(o.Item, 3) + "?", 2),
                Repeat r => (Render(r.Item, 3) + (r.AtLeastOnce ? "+" : "*"), 2),
                Literal l => ($"'{l.Text}'", 3),
                Reference r => (r.Name, 3),
                CharacterClass c => (c.Text, 3),
            };
            return strength < context ? $"( {text} )" : text;
        }
    }
}
