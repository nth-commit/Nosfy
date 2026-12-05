using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace Nosfy.ParserGenerator
{
    /// <summary>
    /// The places in the syntactic productions where a parser can report what it expected: each
    /// literal, each name and each parenthesized choice. The generated <c>Position</c> enum has
    /// a member per place, which a grammar's <c>ExpectedLabel</c> can word.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A member is named <c>{Production}_{Item}</c>: <c>Rule_Identifier</c>. A keyword is its
    /// words in Pascal case, punctuation its name (<c>Dot</c>, <c>OpenParen</c>), a name its
    /// own (<c>Indent</c> for INDENT), and a choice <c>Choice</c>.
    /// </para>
    /// <para>
    /// When that name isn't unique in the production, the token before the item joins it:
    /// <c>FixAction_Todo_String</c>. Choices are numbered instead: <c>FixAction_Choice2</c>. A name
    /// still not unique gets a number too.
    /// </para>
    /// </remarks>
    internal sealed class Positions
    {
        private readonly Dictionary<object, string> _names = new Dictionary<object, string>(GrammarAnalysis.ReferenceComparer.Instance);

        private Positions(ImmutableArray<(string Name, string Summary)> members) => Members = members;

        /// <summary>Each member's name and summary, in the grammar's order.</summary>
        public ImmutableArray<(string Name, string Summary)> Members { get; }

        /// <summary>The member for <paramref name="node"/>, or null when it is no place a parser reports.</summary>
        public string? NameOf(GrammarNode node) => node.Value is { } value && _names.TryGetValue(value, out var name) ? name : null;

        public static Positions Build(GrammarFile file, IEnumerable<string> productions, Func<string, bool> isTerminal)
        {
            var members = ImmutableArray.CreateBuilder<(string, string)>();
            var names = new List<(object Node, string Name)>();
            foreach (var production in productions)
            {
                var body = file.Productions[production];
                var items = new List<(GrammarNode Node, string Item, string? Before)>();
                Collect(body, null, items, isTerminal, top: true);

                var counts = items.GroupBy(i => i.Item, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
                var first = items.Select(i => counts[i.Item] == 1 || i.Item == "Choice" ? i.Item : (i.Before != null ? i.Before + "_" : "") + i.Item).ToList();
                var seen = new Dictionary<string, int>(StringComparer.Ordinal);
                var taken = new HashSet<string>(first.GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() == 1).Select(g => g.Key), StringComparer.Ordinal);
                for (var i = 0; i < items.Count; i++)
                {
                    var name = first[i];
                    if (!taken.Contains(name))
                    {
                        // Still shared: number each after the first.
                        seen.TryGetValue(name, out var n);
                        seen[name] = ++n;
                        name = n == 1 ? name : name + n;
                    }

                    var member = production + "_" + name;
                    names.Add((items[i].Node.Value!, member));
                    members.Add((member, Summary(production, body, items[i].Node)));
                }
            }

            var positions = new Positions(members.ToImmutable());
            foreach (var (node, name) in names)
            {
                positions._names[node] = name;
            }

            return positions;
        }

        /// <summary>The places in <paramref name="node"/>, in order, each with the item's name and the token before it.</summary>
        private static void Collect(GrammarNode node, string? before, List<(GrammarNode, string, string?)> items, Func<string, bool> isTerminal, bool top = false)
        {
            switch (node.Value)
            {
                case Literal l:
                    items.Add((node, LiteralName(l.Text), before));
                    break;
                case Reference r:
                    items.Add((node, isTerminal(r.Name) ? Pascal(Emitter.KindName(r.Name)) : r.Name, before));
                    break;
                case Alternatives a:
                    items.Add((node, "Choice", before));
                    foreach (var option in a.Options)
                    {
                        Collect(option, null, items, isTerminal);
                    }

                    break;
                case Sequence s:
                    string? previous = before;
                    foreach (var item in s.Items)
                    {
                        Collect(item, previous, items, isTerminal);
                        previous = TokenName(item, isTerminal);
                    }

                    break;
                case Optional o:
                    Collect(o.Item, before, items, isTerminal);
                    break;
                case Repeat r:
                    Collect(r.Item, before, items, isTerminal);
                    break;
            }
        }

        /// <summary>The item's name when it is a token, which an item after it can take into its name.</summary>
        private static string? TokenName(GrammarNode node, Func<string, bool> isTerminal) => node.Value switch
        {
            Literal l => LiteralName(l.Text),
            Reference r when isTerminal(r.Name) => Pascal(Emitter.KindName(r.Name)),
            _ => null,
        };

        private static string LiteralName(string text) => Emitter.IsKeyword(text) ? Pascal(text) : PunctuationName(text);

        /// <summary><c>upper_snake</c> is <c>UpperSnake</c>; <c>NEWLINE</c>'s kind <c>Newline</c> stays.</summary>
        private static string Pascal(string text)
        {
            var result = new StringBuilder();
            foreach (var part in text.Split(new[] { '_' }, StringSplitOptions.RemoveEmptyEntries))
            {
                result.Append(char.ToUpperInvariant(part[0])).Append(part.Substring(1));
            }

            return result.Length > 0 ? result.ToString() : "Underscore";
        }

        private static string PunctuationName(string text)
        {
            var result = new StringBuilder();
            foreach (var c in text)
            {
                result.Append(c switch
                {
                    '(' => "OpenParen",
                    ')' => "CloseParen",
                    '[' => "OpenBracket",
                    ']' => "CloseBracket",
                    '{' => "OpenBrace",
                    '}' => "CloseBrace",
                    '<' => "LessThan",
                    '>' => "GreaterThan",
                    '.' => "Dot",
                    ',' => "Comma",
                    ':' => "Colon",
                    ';' => "Semicolon",
                    '=' => "Equals",
                    '*' => "Star",
                    '+' => "Plus",
                    '-' => "Minus",
                    '/' => "Slash",
                    '\\' => "Backslash",
                    '!' => "Bang",
                    '?' => "Question",
                    '@' => "At",
                    '#' => "Hash",
                    '$' => "Dollar",
                    '%' => "Percent",
                    '^' => "Caret",
                    '&' => "Ampersand",
                    '|' => "Bar",
                    '~' => "Tilde",
                    '`' => "Backtick",
                    '"' => "Quote",
                    '\'' => "Apostrophe",
                    _ => char.IsLetterOrDigit(c) ? c.ToString() : "Symbol",
                });
            }

            return result.ToString();
        }

        /// <summary>
        /// The production with a <c>^</c> after the item: <c>FixAction ::= ... | 'todo' String ^ FixTarget? | ...</c>.
        /// A production's own choice is the place where it chooses an option.
        /// </summary>
        private static string Summary(string production, GrammarNode body, GrammarNode item) =>
            ReferenceEquals(body.Value, item.Value)
                ? $"Where {production} chooses one of its options."
                : Quote(production, body, n => ReferenceEquals(n.Value, item.Value));

        /// <summary>
        /// The production with a <c>^</c> after each item <paramref name="marked"/> picks. When
        /// they all stand in one option of the production's own choice, that option alone.
        /// </summary>
        public static string Quote(string production, GrammarNode body, Func<GrammarNode, bool> marked)
        {
            if (body.Value is Alternatives top
                && top.Options.Select((o, i) => (o, i)).Where(x => Contains(x.o, marked)).Select(x => x.i).ToList() is { Count: 1 } one)
            {
                var index = one[0];
                var text = Render(top.Options[index], marked, 1);
                return $"{production} ::= {(index > 0 ? "... | " : "")}{text}{(index < top.Options.Length - 1 ? " | ..." : "")}";
            }

            return $"{production} ::= {Render(body, marked, 0)}";
        }

        private static bool Contains(GrammarNode node, Func<GrammarNode, bool> marked) =>
            marked(node) || node.Children.Any(c => Contains(c, marked));

        /// <summary><see cref="GrammarAnalysis.Render(GrammarNode)"/>, with a <c>^</c> after each item <paramref name="marked"/> picks.</summary>
        /// <remarks>The <c>^</c> after an item that is optional or repeated follows its <c>?</c>, <c>*</c> or <c>+</c>.</remarks>
        private static string Render(GrammarNode node, Func<GrammarNode, bool> marked, int context, bool mark = true)
        {
            // Binding strength: alternatives 0, sequence 1, everything else 2.
            var (text, strength) = node.Value switch
            {
                Alternatives a => (string.Join(" | ", a.Options.Select(o => Render(o, marked, 1))), 0),
                Sequence { Items.Length: 1 } s => (Render(s.Items[0], marked, context, mark), 3),
                Sequence s => (string.Join(" ", s.Items.Select(i => Render(i, marked, 2))), 1),
                Optional o => (Render(o.Item, marked, 3, mark: false) + "?" + Marker(o.Item), 2),
                Repeat r => (Render(r.Item, marked, 3, mark: false) + (r.AtLeastOnce ? "+" : "*") + Marker(r.Item), 2),
                Literal l => ($"'{l.Text}'", 3),
                Reference r => (r.Name, 3),
                CharacterClass c => (c.Text, 3),
                _ => ("", 3),
            };
            text = strength < context ? $"( {text} )" : text;
            return mark && marked(node) ? text + " ^" : text;

            string Marker(GrammarNode inner) =>
                marked(inner) || (inner.Value is Sequence { Items.Length: 1 } one && marked(one.Items[0]))
                    ? " ^"
                    : "";
        }
    }
}
