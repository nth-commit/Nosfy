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
    /// <param name="Names">
    /// The options' names, from a <c>/*= Name */</c> comment after an option; null for an option
    /// without one. Default when no option has one.
    /// </param>
    /// <param name="Comments">
    /// For a production's own choice, the comment after each option; null for an option without
    /// one. Default when no option has one, and for a choice inside a production.
    /// </param>
    public sealed record Alternatives(ImmutableArray<GrammarNode> Options, ImmutableArray<string?> Names = default, ImmutableArray<string?> Comments = default);

    /// <summary><c>a b</c></summary>
    public sealed record Sequence(ImmutableArray<GrammarNode> Items);

    /// <summary><c>a?</c></summary>
    public sealed record Optional(GrammarNode Item);

    /// <summary><c>a*</c>, or <c>a+</c> when <paramref name="AtLeastOnce"/>.</summary>
    public sealed record Repeat(GrammarNode Item, bool AtLeastOnce);

    /// <summary><c>'text'</c>: a keyword or punctuation.</summary>
    public sealed record Literal(string Text);

    /// <summary>A production's name.</summary>
    public sealed record Reference(string Name);

    /// <summary>A grammar file: its productions.</summary>
    /// <param name="First">The production the file defines first; null in a file with none.</param>
    /// <param name="Comments">The comment after each production that has one, by name.</param>
    public sealed record GrammarFile(ImmutableDictionary<string, GrammarNode> Productions, string? First, ImmutableDictionary<string, string>? Comments = null);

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
        private static readonly Regex OptionNameText = new Regex(@"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*$");

        /// <returns>Each production's expression, by name.</returns>
        public static ImmutableDictionary<string, GrammarNode> Read(string text) => ReadFile(text).Productions;

        /// <summary>
        /// Reads the productions. A comment that starts with an equals sign names the option of a
        /// choice it follows: <c>'(' Line ')' /*= Parenthesized */</c>.
        /// </summary>
        /// <remarks>
        /// Other comments are documentation, and change nothing the parser does. The comments
        /// after a production, up to a blank line, are the production's. In a production that is
        /// a choice, the comments after an option, before the next <c>|</c>, are the option's, and
        /// so are those on the same line as the last option.
        /// </remarks>
        public static GrammarFile ReadFile(string text)
        {
            var all = Tokenize(text);
            var tokens = all.Where(t => t.Kind != "comment").ToList();

            // The comments after each token, before the next one.
            var following = new List<(int Start, int End, string Text)>[tokens.Count];
            var at = -1;
            foreach (var token in all)
            {
                if (token.Kind != "comment")
                {
                    following[++at] = new List<(int Start, int End, string Text)>();
                }
                else if (at >= 0)
                {
                    following[at].Add((token.Start, token.End, token.Value));
                }
            }

            // A production is NAME '::=' body, up to the next NAME '::='.
            var starts = Enumerable.Range(0, Math.Max(0, tokens.Count - 1))
                .Where(k => tokens[k].Kind == "name" && tokens[k + 1].Kind == "::=")
                .ToList();
            var productions = ImmutableDictionary.CreateBuilder<string, GrammarNode>();
            var comments = ImmutableDictionary.CreateBuilder<string, string>();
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
                var node = new ExpressionReader(tokens.GetRange(body, end - body), name, i => following[body + i]).Read();

                // After the last token: the comments on its line, then those on the lines after it, up to a blank line.
                var last = tokens[end - 1];
                var sameLine = new List<string>();
                var below = new List<string>();
                var previous = last.End;
                foreach (var comment in end - 1 >= body ? following[end - 1] : new List<(int Start, int End, string Text)>())
                {
                    var gap = text.Substring(previous, comment.Start - previous);
                    if (BlankLine.IsMatch(gap))
                    {
                        break;
                    }

                    (gap.Contains("\n") || below.Count > 0 ? below : sameLine).Add(Clean(comment.Text));
                    previous = comment.End;
                }

                if (node.Value is Alternatives alternatives)
                {
                    if (sameLine.Count > 0)
                    {
                        var options = alternatives.Comments.IsDefault ? new string?[alternatives.Options.Length] : alternatives.Comments.ToArray();
                        options[options.Length - 1] = Join(sameLine);
                        node = alternatives with { Comments = options.ToImmutableArray() };
                    }
                }
                else
                {
                    below.InsertRange(0, sameLine);
                }

                productions[name] = node;
                if (below.Count > 0)
                {
                    comments[name] = Join(below);
                }
            }

            return new GrammarFile(productions.ToImmutable(), starts.Count > 0 ? tokens[starts[0]].Value : null, comments.ToImmutable());
        }

        private static readonly Regex BlankLine = new Regex(@"\n[ \t\r]*\n");

        private static string Join(IEnumerable<string> comments) => string.Join("\n\n", comments);

        /// <summary>
        /// A comment's text without its delimiters: its first line, and the lines after it without
        /// the indentation they share.
        /// </summary>
        private static string Clean(string comment)
        {
            var lines = comment.Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).ToList();
            lines[0] = lines[0].Trim();
            var rest = lines.Skip(1).Where(l => l.Length > 0).ToList();
            var indent = rest.Count == 0 ? 0 : rest.Min(l => l.Length - l.TrimStart().Length);
            for (var i = 1; i < lines.Count; i++)
            {
                lines[i] = lines[i].Length >= indent ? lines[i].Substring(indent) : "";
            }

            return string.Join("\n", lines).Trim('\n');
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

        /// <summary>The tokens, each with where it starts and ends; a plain comment is a token of kind "comment".</summary>
        private static List<(string Kind, string Value, int Start, int End)> Tokenize(string text)
        {
            var tokens = new List<(string Kind, string Value, int Start, int End)>();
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

                    if (i + 2 < end && text[i + 2] == '=')
                    {
                        var option = OptionNameText.Match(text.Substring(i + 3, end - i - 3));
                        if (!option.Success)
                        {
                            throw new GrammarException($"an option name comment holds one C# name: {text.Substring(i, end + 2 - i)}");
                        }

                        tokens.Add(("option", option.Groups[1].Value, i, end + 2));
                    }
                    else
                    {
                        tokens.Add(("comment", text.Substring(i + 2, end - i - 2), i, end + 2));
                    }

                    i = end + 2;
                }
                else if (string.CompareOrdinal(text, i, "::=", 0, 3) == 0)
                {
                    tokens.Add(("::=", "::=", i, i + 3));
                    i += 3;
                }
                else if (c == '\'' || c == '"')
                {
                    var end = text.IndexOf(c, i + 1);
                    if (end < 0)
                    {
                        throw new GrammarException($"unterminated literal at offset {i}");
                    }

                    tokens.Add(("lit", text.Substring(i + 1, end - i - 1), i, end + 1));
                    i = end + 1;
                }
                else if (c == '[')
                {
                    var end = text.IndexOf(']', i + 1);
                    if (end < 0)
                    {
                        throw new GrammarException($"unterminated character class at offset {i}");
                    }

                    tokens.Add(("cls", text.Substring(i, end - i + 1), i, end + 1));
                    i = end + 1;
                }
                else if (HexChar.Match(text, i) is { Success: true } hex)
                {
                    tokens.Add(("cls", hex.Value, i, i + hex.Length));
                    i += hex.Length;
                }
                else if ("|()?*+".IndexOf(c) >= 0)
                {
                    tokens.Add((c.ToString(), c.ToString(), i, i + 1));
                    i++;
                }
                else if (Name.Match(text, i) is { Success: true } name)
                {
                    tokens.Add(("name", name.Value, i, i + name.Length));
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
            private readonly List<(string Kind, string Value, int Start, int End)> _tokens;
            private readonly string _production;
            private readonly Func<int, List<(int Start, int End, string Text)>> _following;
            private int _pos;
            private int _depth;

            /// <param name="following">The comments after the token at an index.</param>
            public ExpressionReader(List<(string Kind, string Value, int Start, int End)> tokens, string production, Func<int, List<(int Start, int End, string Text)>> following)
            {
                _tokens = tokens;
                _production = production;
                _following = following;
            }

            private string? Kind => _pos < _tokens.Count ? _tokens[_pos].Kind : null;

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
                var top = _depth++ == 0;
                var options = new List<GrammarNode> { Sequence() };
                var names = new List<string?> { OptionName() };
                var comments = new List<string?>();
                while (Kind == "|")
                {
                    // The comments before the bar are the option's; the last option's are read with the production's.
                    comments.Add(top ? OptionComment() : null);
                    _pos++;
                    options.Add(Sequence());
                    names.Add(OptionName());
                }

                comments.Add(null);
                _depth--;

                if (options.Count == 1)
                {
                    return names[0] is { } name
                        ? throw new GrammarException($"the option name {name} in {_production} follows no option of a choice")
                        : options[0];
                }

                return new Alternatives(
                    options.ToImmutableArray(),
                    Names: names.Any(n => n != null) ? names.ToImmutableArray() : default,
                    Comments: comments.Any(c => c != null) ? comments.ToImmutableArray() : default);
            }

            /// <summary>The comments between the option just read and the bar after it.</summary>
            private string? OptionComment()
            {
                var comments = _following(_pos - 1).Select(c => Clean(c.Text)).ToList();
                return comments.Count > 0 ? Join(comments) : null;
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
                var (kind, value, _, _) = _tokens[_pos++];
                switch (kind)
                {
                    case "(":
                        var node = Alternatives();
                        if (Kind != ")")
                        {
                            throw new GrammarException($"unbalanced parentheses in {_production}");
                        }

                        _pos++;
                        return node;
                    case "lit":
                        return new Literal(value);
                    case "name":
                        return new Reference(value);
                    case "cls":
                        return new CharacterClass(value);
                    default:
                        throw new GrammarException($"unexpected '{value}' in {_production}");
                }
            }
        }
    }
}
