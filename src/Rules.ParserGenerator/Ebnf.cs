using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rules.ParserGenerator
{
    /// <summary>A grammar expression, as read from grammar/rules.ebnf.</summary>
    public union GrammarNode(Alternatives, Sequence, Optional, Repeat, Literal, Reference, CharacterClass)
    {
        public IEnumerable<GrammarNode> Children => this switch
        {
            Alternatives a => a.Options,
            Sequence s => s.Items,
            Optional o => new[] { o.Item },
            Repeat r => new[] { r.Item },
            Literal => Array.Empty<GrammarNode>(),
            Reference => Array.Empty<GrammarNode>(),
            CharacterClass => Array.Empty<GrammarNode>(),
        };
    }

    /// <summary><c>a | b</c></summary>
    /// <param name="Label">What a parser calls the choice in a syntax error, from a <c>/*: "label" */</c> comment after its closing parenthesis.</param>
    /// <param name="Names">
    /// The options' names, from a <c>/*= Name */</c> comment after an option; null for an option
    /// without one. Default when no option has one.
    /// </param>
    public sealed record Alternatives(ImmutableArray<GrammarNode> Options, string? Label = null, ImmutableArray<string?> Names = default);

    /// <summary><c>a b</c></summary>
    public sealed record Sequence(ImmutableArray<GrammarNode> Items);

    /// <summary><c>a?</c></summary>
    public sealed record Optional(GrammarNode Item);

    /// <summary><c>a*</c>, or <c>a+</c> when <paramref name="AtLeastOnce"/>.</summary>
    public sealed record Repeat(GrammarNode Item, bool AtLeastOnce);

    /// <summary><c>'text'</c>: a keyword or punctuation.</summary>
    /// <param name="Label">What a parser calls it in a syntax error, from a <c>/*: "label" */</c> comment after it.</param>
    public sealed record Literal(string Text, string? Label = null);

    /// <summary>A production's name.</summary>
    /// <param name="Label">What a parser calls it here in a syntax error, from a <c>/*: "label" */</c> comment after it.</param>
    public sealed record Reference(string Name, string? Label = null);

    /// <summary>A grammar file: its productions, and the labels some of them carry.</summary>
    /// <param name="First">The production the file defines first; null in a file with none.</param>
    /// <param name="Labels">
    /// What a parser calls a production in a syntax error, from a <c>/*: "label" */</c>
    /// comment at the start of its body: <c>Line ::= /*: "a condition" */ OrExpr Locate? | Locate</c>.
    /// </param>
    public sealed record GrammarFile(ImmutableDictionary<string, GrammarNode> Productions, ImmutableDictionary<string, string> Labels, string? First);

    /// <summary><c>[a-z]</c> or <c>#x20</c>: lexical productions only.</summary>
    public sealed record CharacterClass(string Text);

    /// <summary>The grammar file itself is malformed.</summary>
    public sealed class GrammarException : Exception
    {
        public GrammarException(string message)
            : base("grammar: " + message)
        {
        }
    }

    /// <summary>Reads the W3C-style EBNF used by grammar/rules.ebnf.</summary>
    public static class Ebnf
    {
        private static readonly Regex Name = new Regex(@"\G[A-Za-z][A-Za-z0-9_]*");
        private static readonly Regex HexChar = new Regex(@"\G#x[0-9A-Fa-f]+");
        private static readonly Regex LabelText = new Regex(@"^\s*""([^""]*)""\s*$");
        private static readonly Regex OptionNameText = new Regex(@"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*$");

        /// <returns>Each production's expression, by name.</returns>
        public static ImmutableDictionary<string, GrammarNode> Read(string text) => ReadFile(text).Productions;

        /// <summary>
        /// Reads the productions and their labels. A comment that starts with a colon holds a
        /// label, a quoted string: at the start of a production's body it labels the
        /// production, after a literal or a name it labels that occurrence, and after a
        /// parenthesized choice it labels the choice. A comment that starts with an equals sign
        /// names the option of a choice it follows: <c>'(' Line ')' /*= Parenthesized */</c>.
        /// Other comments are ignored.
        /// </summary>
        public static GrammarFile ReadFile(string text)
        {
            var tokens = Tokenize(text);

            // A production is NAME '::=' body, up to the next NAME '::='.
            var starts = Enumerable.Range(0, Math.Max(0, tokens.Count - 1))
                .Where(k => tokens[k].Kind == "name" && tokens[k + 1].Kind == "::=")
                .ToList();
            var productions = ImmutableDictionary.CreateBuilder<string, GrammarNode>();
            var labels = ImmutableDictionary.CreateBuilder<string, string>();
            for (var i = 0; i < starts.Count; i++)
            {
                var k = starts[i];
                var end = i + 1 < starts.Count ? starts[i + 1] : tokens.Count;
                var name = tokens[k].Value;
                if (productions.ContainsKey(name))
                {
                    throw new GrammarException($"{name} defined twice");
                }

                var body = k + 2;
                if (body < end && tokens[body].Kind == "label")
                {
                    labels[name] = tokens[body].Value;
                    body++;
                }

                productions[name] = new ExpressionReader(tokens.GetRange(body, end - body), name).Read();
            }

            return new GrammarFile(productions.ToImmutable(), labels.ToImmutable(), starts.Count > 0 ? tokens[starts[0]].Value : null);
        }

        /// <summary>The productions reachable from <paramref name="start"/>, not following into <paramref name="stop"/>.</summary>
        public static ImmutableHashSet<string> Reachable(IReadOnlyDictionary<string, GrammarNode> productions, string start, ISet<string> stop)
        {
            var seen = new HashSet<string>();
            var todo = new Stack<string>(new[] { start });
            while (todo.Count > 0)
            {
                var name = todo.Pop();
                if (stop.Contains(name) || !seen.Add(name) || !productions.TryGetValue(name, out var body))
                {
                    continue;
                }

                foreach (var node in Descendants(body))
                {
                    if (node.Value is Reference reference)
                    {
                        todo.Push(reference.Name);
                    }
                }
            }

            return seen.ToImmutableHashSet();
        }

        /// <summary>Every literal in the named productions.</summary>
        public static ImmutableHashSet<string> Literals(IReadOnlyDictionary<string, GrammarNode> productions, IEnumerable<string> names) =>
            names.Where(productions.ContainsKey)
                .SelectMany(n => Descendants(productions[n]))
                .Select(n => n.Value)
                .OfType<Literal>()
                .Select(l => l.Text)
                .ToImmutableHashSet();

        private static IEnumerable<GrammarNode> Descendants(GrammarNode node)
        {
            var stack = new Stack<GrammarNode>(new[] { node });
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                yield return current;
                foreach (var child in current.Children)
                {
                    stack.Push(child);
                }
            }
        }

        private static List<(string Kind, string Value)> Tokenize(string text)
        {
            var tokens = new List<(string Kind, string Value)>();
            var i = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (char.IsWhiteSpace(c))
                {
                    i++;
                }
                else if (string.CompareOrdinal(text, i, "/*", 0, 2) == 0)
                {
                    var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        throw new GrammarException("unterminated comment");
                    }

                    if (i + 2 < end && text[i + 2] == ':')
                    {
                        var label = LabelText.Match(text.Substring(i + 3, end - i - 3));
                        if (!label.Success)
                        {
                            throw new GrammarException($"a label comment holds one quoted string: {text.Substring(i, end + 2 - i)}");
                        }

                        tokens.Add(("label", label.Groups[1].Value));
                    }
                    else if (i + 2 < end && text[i + 2] == '=')
                    {
                        var option = OptionNameText.Match(text.Substring(i + 3, end - i - 3));
                        if (!option.Success)
                        {
                            throw new GrammarException($"an option name comment holds one C# name: {text.Substring(i, end + 2 - i)}");
                        }

                        tokens.Add(("option", option.Groups[1].Value));
                    }

                    i = end + 2;
                }
                else if (string.CompareOrdinal(text, i, "::=", 0, 3) == 0)
                {
                    tokens.Add(("::=", "::="));
                    i += 3;
                }
                else if (c == '\'' || c == '"')
                {
                    var end = text.IndexOf(c, i + 1);
                    if (end < 0)
                    {
                        throw new GrammarException($"unterminated literal at offset {i}");
                    }

                    tokens.Add(("lit", text.Substring(i + 1, end - i - 1)));
                    i = end + 1;
                }
                else if (c == '[')
                {
                    var end = text.IndexOf(']', i + 1);
                    if (end < 0)
                    {
                        throw new GrammarException($"unterminated character class at offset {i}");
                    }

                    tokens.Add(("cls", text.Substring(i, end - i + 1)));
                    i = end + 1;
                }
                else if (HexChar.Match(text, i) is { Success: true } hex)
                {
                    tokens.Add(("cls", hex.Value));
                    i += hex.Length;
                }
                else if ("|()?*+".IndexOf(c) >= 0)
                {
                    tokens.Add((c.ToString(), c.ToString()));
                    i++;
                }
                else if (Name.Match(text, i) is { Success: true } name)
                {
                    tokens.Add(("name", name.Value));
                    i += name.Length;
                }
                else
                {
                    throw new GrammarException($"unexpected '{c}' at offset {i}");
                }
            }

            return tokens;
        }

        /// <summary>Alt ::= Seq ('|' Seq)*, Seq ::= Postfix*, Postfix ::= Atom ('?' | '*' | '+')*.</summary>
        private sealed class ExpressionReader
        {
            private readonly List<(string Kind, string Value)> _tokens;
            private readonly string _production;
            private int _pos;

            public ExpressionReader(List<(string Kind, string Value)> tokens, string production)
            {
                _tokens = tokens;
                _production = production;
            }

            private string? Kind => _pos < _tokens.Count ? _tokens[_pos].Kind : null;

            /// <summary>The label comment right after a literal or name, if there is one.</summary>
            private string? Label()
            {
                if (Kind != "label")
                {
                    return null;
                }

                return _tokens[_pos++].Value;
            }

            public GrammarNode Read()
            {
                var node = Alternatives();
                if (_pos != _tokens.Count)
                {
                    throw new GrammarException($"trailing tokens in {_production}");
                }

                return node;
            }

            private GrammarNode Alternatives()
            {
                var options = new List<GrammarNode> { Sequence() };
                var names = new List<string?> { OptionName() };
                while (Kind == "|")
                {
                    _pos++;
                    options.Add(Sequence());
                    names.Add(OptionName());
                }

                if (options.Count == 1)
                {
                    return names[0] is { } name
                        ? throw new GrammarException($"the option name {name} in {_production} follows no option of a choice")
                        : options[0];
                }

                return new Alternatives(options.ToImmutableArray(), Names: names.Any(n => n != null) ? names.ToImmutableArray() : default);
            }

            /// <summary>The option name comment right after an option, if there is one.</summary>
            private string? OptionName() => Kind == "option" ? _tokens[_pos++].Value : null;

            private GrammarNode Sequence()
            {
                var items = new List<GrammarNode>();
                while (Kind != null && Kind != "|" && Kind != ")" && Kind != "option")
                {
                    items.Add(Postfix());
                }

                if (items.Count == 0)
                {
                    throw new GrammarException($"empty expression in {_production}");
                }

                return items.Count == 1 ? items[0] : new Sequence(items.ToImmutableArray());
            }

            private GrammarNode Postfix()
            {
                var node = Atom();
                while (Kind is "?" or "*" or "+")
                {
                    node = Kind == "?" ? new Optional(node) : new Repeat(node, AtLeastOnce: Kind == "+");
                    _pos++;
                }

                return node;
            }

            private GrammarNode Atom()
            {
                var (kind, value) = _tokens[_pos++];
                switch (kind)
                {
                    case "(":
                        var node = Alternatives();
                        if (Kind != ")")
                        {
                            throw new GrammarException($"unbalanced parentheses in {_production}");
                        }

                        _pos++;
                        if (Label() is { } label)
                        {
                            node = node.Value is Alternatives a
                                ? a with { Label = label }
                                : throw new GrammarException($"a label after a parenthesized group labels a choice; the group in {_production} has none");
                        }

                        return node;
                    case "lit":
                        return new Literal(value, Label());
                    case "name":
                        return new Reference(value, Label());
                    case "cls":
                        return new CharacterClass(value);
                    default:
                        throw new GrammarException($"unexpected '{value}' in {_production}");
                }
            }
        }
    }
}
