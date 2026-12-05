using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Rules.ParserGenerator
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
    /// The syntactic productions as plain BNF, with what a parser needs to know about them.
    /// An alternative, an optional part and a repetition each become a rule of its own,
    /// so every choice in the grammar is a rule with two or more options, and the
    /// analysis is strong LL(k): which k tokens can start each option of each rule.
    /// </summary>
    public sealed class GrammarAnalysis
    {
        /// <summary>The token after the last one.</summary>
        public const string EndOfFile = "end of file";

        /// <summary>What precedes the first token.</summary>
        public const string StartOfFile = "start of file";

        // A token sequence is its tokens joined by Separator; the empty string is no tokens.
        private const char Separator = '\u0001';

        private readonly List<KeyValuePair<string, Rule>> _rules;
        private readonly Dictionary<string, Rule> _byName;
        private readonly Dictionary<object, string> _ruleOf = new Dictionary<object, string>(ReferenceComparer.Instance);
        private readonly Dictionary<object, ImmutableArray<string>> _symbolsOf = new Dictionary<object, ImmutableArray<string>>(ReferenceComparer.Instance);
        private readonly Dictionary<string, HashSet<string>> _first;
        private readonly Dictionary<string, HashSet<string>> _follow;
        private readonly Dictionary<string, HashSet<string>> _last = new Dictionary<string, HashSet<string>>();
        private readonly Dictionary<string, bool> _nullable = new Dictionary<string, bool>();
        private readonly Dictionary<string, HashSet<string>> _precede = new Dictionary<string, HashSet<string>>();

        /// <summary>One way through a choice: what it is called, and the symbols it reads.</summary>
        public sealed record Option(string Label, ImmutableArray<string> Symbols);

        /// <summary>A plain BNF rule: one production, or one choice nested in it.</summary>
        public sealed record Rule(string Choice, ImmutableArray<Option> Options);

        private GrammarAnalysis(
            IReadOnlyDictionary<string, GrammarNode> productions,
            string start,
            IEnumerable<string> syntactic,
            IReadOnlyDictionary<string, string> terminals,
            int k)
        {
            K = k;
            _rules = Desugar(productions, syntactic.Where(productions.ContainsKey).OrderBy(n => n, StringComparer.Ordinal), terminals);
            _byName = _rules.ToDictionary(r => r.Key, r => r.Value);
            _first = First();
            _follow = Follow(start);
            LastAndNullable();
            Precede(start);
        }

        /// <summary>How many tokens the analysis looks ahead.</summary>
        public int K { get; }

        /// <param name="productions">Every production of the grammar.</param>
        /// <param name="start">The production a file is.</param>
        /// <param name="syntactic">The productions to analyse: those reachable from <paramref name="start"/>.</param>
        /// <param name="terminals">Lexical productions the syntactic ones refer to, and the token each stands for.</param>
        /// <param name="k">How many tokens a parser may look ahead.</param>
        public static GrammarAnalysis Analyze(
            IReadOnlyDictionary<string, GrammarNode> productions,
            string start,
            IEnumerable<string> syntactic,
            IReadOnlyDictionary<string, string> terminals,
            int k) =>
            new GrammarAnalysis(productions, start, syntactic, terminals, k);

        /// <summary>The choices whose options the next k tokens can't tell apart.</summary>
        public ImmutableArray<LookaheadConflict> Conflicts()
        {
            var conflicts = ImmutableArray.CreateBuilder<LookaheadConflict>();
            foreach (var pair in _rules)
            {
                var rule = pair.Value;
                var lookahead = Enumerable.Range(0, rule.Options.Length).Select(i => Lookahead(pair.Key, i)).ToList();
                for (var i = 0; i < rule.Options.Length; i++)
                {
                    for (var j = i + 1; j < rule.Options.Length; j++)
                    {
                        var shared = lookahead[i].Intersect(lookahead[j])
                            .OrderBy(s => s, StringComparer.Ordinal)
                            .Select(s => string.Join(" ", Split(s)))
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

        // ------------------------------------------------------------ queries

        public Rule RuleNamed(string name) => _byName[name];

        /// <summary>Whether the symbol is a token, as opposed to a rule.</summary>
        public bool IsTerminal(string symbol) => !_byName.ContainsKey(symbol);

        /// <summary>The rule an alternative, optional part or repetition became.</summary>
        public string RuleOf(GrammarNode choice) => _ruleOf[choice.Value!];

        /// <summary>The BNF symbols a node of a production reads.</summary>
        public ImmutableArray<string> SymbolsOf(GrammarNode node) => _symbolsOf[node.Value!];

        /// <summary>The k-token sequences that start option <paramref name="option"/> of <paramref name="rule"/>, what follows the rule included.</summary>
        public HashSet<string> Lookahead(string rule, int option) =>
            Concat(FirstOf(_byName[rule].Options[option].Symbols), _follow[rule]);

        /// <summary>The k-token sequences that can come after <paramref name="symbols"/> within <paramref name="rule"/>.</summary>
        public HashSet<string> FollowOf(IEnumerable<string> symbols, string rule) =>
            Concat(FirstOf(symbols), _follow[rule]);

        /// <summary>The tokens that can come right before the rule: a token, or <see cref="StartOfFile"/>.</summary>
        public IReadOnlyCollection<string> PrecedeOf(string rule) => _precede[rule];

        /// <summary>The tokens that can end <paramref name="symbols"/>, and whether they can be empty.</summary>
        public (HashSet<string> Last, bool Nullable) LastOf(IEnumerable<string> symbols)
        {
            var last = new HashSet<string>(StringComparer.Ordinal);
            foreach (var symbol in symbols.Reverse())
            {
                if (IsTerminal(symbol))
                {
                    last.Add(symbol);
                    return (last, false);
                }

                last.UnionWith(_last[symbol]);
                if (!_nullable[symbol])
                {
                    return (last, false);
                }
            }

            return (last, true);
        }

        /// <summary>The tokens of a sequence, as the analysis joined them.</summary>
        public static ImmutableArray<string> Split(string sequence) =>
            sequence.Length == 0 ? ImmutableArray<string>.Empty : sequence.Split(Separator).ToImmutableArray();

        // ------------------------------------------------------------ EBNF to BNF

        /// <summary>
        /// Turns each production into BNF rules. A nested alternative, an optional part and a
        /// repetition each become a rule named after the production with a '#' and a number.
        /// </summary>
        private List<KeyValuePair<string, Rule>> Desugar(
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
                    var symbols = Read(node);
                    _symbolsOf[node.Value!] = symbols;
                    return symbols;
                }

                ImmutableArray<string> Read(GrammarNode node)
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
                                a,
                                $"{production}, in {Render(a)}",
                                a.Options.Select(o => new Option(Render(o), Symbols(o)))));
                        case Optional o:
                            return ImmutableArray.Create(Add(
                                o,
                                $"{production}, at {Render(o)}",
                                new[] { new Option(Render(o.Item), Symbols(o.Item)), new Option("what follows", ImmutableArray<string>.Empty) }));
                        case Repeat r:
                        {
                            var item = Symbols(r.Item);
                            var name = $"{production}#{++fresh}";
                            _ruleOf[r] = name;
                            rules.Add(new KeyValuePair<string, Rule>(name, new Rule(
                                $"{production}, at {Render(r)}",
                                ImmutableArray.Create(new Option(Render(r.Item), item.Add(name)), new Option("what follows", ImmutableArray<string>.Empty)))));
                            return r.AtLeastOnce ? item.Add(name) : ImmutableArray.Create(name);
                        }

                        case CharacterClass c:
                            throw new GrammarException($"character class {c.Text} in a syntactic production");
                    }

                    throw new InvalidOperationException();
                }

                string Add(object node, string choice, IEnumerable<Option> options)
                {
                    var name = $"{production}#{++fresh}";
                    _ruleOf[node] = name;
                    rules.Add(new KeyValuePair<string, Rule>(name, new Rule(choice, options.ToImmutableArray())));
                    return name;
                }

                var body = productions[production];
                ImmutableArray<Option> top;
                if (body.Value is Alternatives alternatives)
                {
                    top = alternatives.Options.Select(o => new Option(Render(o), Symbols(o))).ToImmutableArray();
                    _ruleOf[alternatives] = production;
                }
                else
                {
                    top = ImmutableArray.Create(new Option(Render(body), Symbols(body)));
                }

                rules.Add(new KeyValuePair<string, Rule>(production, new Rule(production, top)));
            }

            return rules;
        }

        // ------------------------------------------------------------ FIRST and FOLLOW

        private static int Length(string sequence) => sequence.Length == 0 ? 0 : sequence.Count(c => c == Separator) + 1;

        private static string Prefix(string sequence, int k) =>
            string.Join(Separator.ToString(), sequence.Split(Separator).Take(k));

        /// <summary>Each sequence of <paramref name="a"/> followed by each of <paramref name="b"/>, cut to k tokens.</summary>
        private HashSet<string> Concat(IEnumerable<string> a, IReadOnlyCollection<string> b)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var x in a)
            {
                if (Length(x) >= K)
                {
                    result.Add(x);
                    continue;
                }

                foreach (var y in b)
                {
                    result.Add(x.Length == 0 ? y : y.Length == 0 ? x : Prefix(x + Separator + y, K));
                }
            }

            return result;
        }

        /// <summary>The first k tokens of everything <paramref name="symbols"/> can read.</summary>
        public HashSet<string> FirstOf(IEnumerable<string> symbols)
        {
            var result = new HashSet<string>(StringComparer.Ordinal) { "" };
            foreach (var symbol in symbols)
            {
                var next = _first.TryGetValue(symbol, out var set) ? set : new HashSet<string>(StringComparer.Ordinal) { symbol };
                result = Concat(result, next);
            }

            return result;
        }

        private Dictionary<string, HashSet<string>> First()
        {
            var first = _rules.ToDictionary(r => r.Key, _ => new HashSet<string>(StringComparer.Ordinal));
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var pair in _rules)
                {
                    foreach (var option in pair.Value.Options)
                    {
                        var sequences = new HashSet<string>(StringComparer.Ordinal) { "" };
                        foreach (var symbol in option.Symbols)
                        {
                            sequences = Concat(sequences, first.TryGetValue(symbol, out var set) ? set : new HashSet<string>(StringComparer.Ordinal) { symbol });
                        }

                        foreach (var sequence in sequences)
                        {
                            changed |= first[pair.Key].Add(sequence);
                        }
                    }
                }
            }

            return first;
        }

        private Dictionary<string, HashSet<string>> Follow(string start)
        {
            var follow = _rules.ToDictionary(r => r.Key, _ => new HashSet<string>(StringComparer.Ordinal));
            follow[start].Add(EndOfFile);
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var pair in _rules)
                {
                    foreach (var option in pair.Value.Options)
                    {
                        for (var i = 0; i < option.Symbols.Length; i++)
                        {
                            if (!follow.TryGetValue(option.Symbols[i], out var after))
                            {
                                continue;
                            }

                            foreach (var sequence in Concat(FirstOf(option.Symbols.Skip(i + 1)), follow[pair.Key]))
                            {
                                changed |= after.Add(sequence);
                            }
                        }
                    }
                }
            }

            return follow;
        }

        // ------------------------------------------------------------ LAST and PRECEDE

        private void LastAndNullable()
        {
            foreach (var pair in _rules)
            {
                _last[pair.Key] = new HashSet<string>(StringComparer.Ordinal);
                _nullable[pair.Key] = false;
            }

            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var pair in _rules)
                {
                    foreach (var option in pair.Value.Options)
                    {
                        var (last, nullable) = LastOf(option.Symbols);
                        foreach (var token in last)
                        {
                            changed |= _last[pair.Key].Add(token);
                        }

                        if (nullable && !_nullable[pair.Key])
                        {
                            _nullable[pair.Key] = true;
                            changed = true;
                        }
                    }
                }
            }
        }

        private void Precede(string start)
        {
            foreach (var pair in _rules)
            {
                _precede[pair.Key] = new HashSet<string>(StringComparer.Ordinal);
            }

            _precede[start].Add(StartOfFile);
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var pair in _rules)
                {
                    foreach (var option in pair.Value.Options)
                    {
                        for (var i = 0; i < option.Symbols.Length; i++)
                        {
                            if (IsTerminal(option.Symbols[i]))
                            {
                                continue;
                            }

                            var (before, nullable) = LastOf(option.Symbols.Take(i));
                            if (nullable)
                            {
                                before.UnionWith(_precede[pair.Key]);
                            }

                            foreach (var token in before)
                            {
                                changed |= _precede[option.Symbols[i]].Add(token);
                            }
                        }
                    }
                }
            }
        }

        // ------------------------------------------------------------ rendering

        /// <summary>The node as the grammar writes it, with parentheses only where they are needed.</summary>
        public static string Render(GrammarNode node) => Render(node, 0);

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

        internal sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();

            public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
