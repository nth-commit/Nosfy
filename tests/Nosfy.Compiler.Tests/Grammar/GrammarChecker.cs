using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using MiniDsl;

namespace Nosfy.Compiler.Tests.Grammar
{
    public enum CheckOutcome
    {
        Ok,
        LexicalError,
        SyntaxError,
        Ambiguous,
    }

    /// <param name="Message">"line:column: what went wrong", or "ok (N tokens)".</param>
    /// <param name="Ambiguities">For an ambiguous parse, the smallest spans with more than one derivation.</param>
    public sealed record CheckResult(CheckOutcome Outcome, string Message, ImmutableArray<string> Ambiguities)
    {
        public override string ToString() => string.Join("\n", Ambiguities.Insert(0, Message));
    }

    /// <summary>
    /// Checks .nosfy files against nosfy.ebnf by interpreting its syntactic
    /// productions directly, so a pass means the file conforms to the grammar as
    /// written. It is independent of the compiler's parser: the two disagreeing means
    /// the grammar and the parser have drifted apart.
    ///
    /// Lexical productions (Identifier, String, Integer, CodeBlock, Comment and the
    /// template productions) are implemented by hand in <see cref="Lex"/>, following
    /// their definitions in the grammar. Static semantics are not checked. Lexical
    /// errors stop the check: unlike the compiler, the checker doesn't recover.
    /// </summary>
    public sealed class GrammarChecker
    {
        /// <summary>Productions implemented by the hand-written lexer, not interpreted.</summary>
        private static readonly ImmutableHashSet<string> Lexical = ImmutableHashSet.Create(
            "Identifier", "IdentStart", "IdentPart", "String", "Escape",
            "Integer", "InlineCode", "AttributeCode", "AttributeChar", "CodeBlock", "Comment",
            "TemplateText", "TemplateChar", "Placeholder", "Todo", "NEWLINE", "INDENT", "DEDENT");

        /// <summary>Lexical productions the syntactic grammar refers to, and the token kind each matches.</summary>
        private static readonly ImmutableDictionary<string, string> Terminals = new Dictionary<string, string>
        {
            ["Identifier"] = "ident",
            ["String"] = "string",
            ["Integer"] = "int",
            ["InlineCode"] = "inline",
            ["AttributeCode"] = "attribute",
            ["CodeBlock"] = "code",
            ["NEWLINE"] = "newline",
            ["INDENT"] = "indent",
            ["DEDENT"] = "dedent",
        }.ToImmutableDictionary();

        private static readonly Regex Word = new Regex("^[A-Za-z_][A-Za-z0-9_]*$");

        /// <summary>Derivation counts stop here; any count above one is an ambiguity.</summary>
        private const int CountCap = 1000;

        private const string Start = "File";

        private readonly ImmutableDictionary<string, GrammarNode> _productions;
        private readonly ImmutableHashSet<string> _syntactic;
        private readonly ImmutableHashSet<string> _keywords;

        /// <summary>Longest first, so `**` lexes as one token.</summary>
        private readonly ImmutableArray<string> _punctuation;

        private GrammarChecker(ImmutableDictionary<string, GrammarNode> productions, ImmutableHashSet<string> syntactic)
        {
            _productions = productions;
            _syntactic = syntactic;
            var literals = Ebnf.Literals(productions, syntactic);
            _keywords = literals.Where(l => Word.IsMatch(l)).ToImmutableHashSet();
            _punctuation = literals.Where(l => !Word.IsMatch(l))
                .OrderByDescending(l => l.Length)
                .ThenBy(l => l, StringComparer.Ordinal)
                .ToImmutableArray();
            UnreachableProductions = productions.Keys
                .Where(n => !syntactic.Contains(n) && !Lexical.Contains(n))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToImmutableArray();
        }

        /// <summary>The words the syntactic productions quote: the reserved keywords.</summary>
        public ImmutableHashSet<string> Keywords => _keywords;

        /// <summary>Everything else the syntactic productions quote, longest first.</summary>
        public ImmutableArray<string> Punctuation => _punctuation;

        /// <summary>
        /// The choices in the syntactic productions whose options the next <paramref name="k"/>
        /// tokens can't tell apart.
        /// </summary>
        public ImmutableArray<LookaheadConflict> LookaheadConflicts(int k) =>
            GrammarAnalysis.Analyze(
                _productions,
                Start,
                _syntactic,
                Terminals.ToDictionary(t => t.Key, t => t.Key),
                k).Conflicts();

        /// <summary>Productions neither reachable from File nor implemented by the lexer.</summary>
        public ImmutableArray<string> UnreachableProductions { get; }

        /// <exception cref="GrammarException">The grammar is malformed or refers to an undefined production.</exception>
        public static GrammarChecker Load(string grammar)
        {
            var productions = Ebnf.Read(grammar);
            var syntactic = Ebnf.Reachable(productions, Start, Lexical);
            var undefined = syntactic.Where(n => !productions.ContainsKey(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (undefined.Count > 0)
            {
                throw new GrammarException($"undefined productions: {string.Join(", ", undefined)}");
            }

            return new GrammarChecker(productions, syntactic);
        }

        public CheckResult Check(string text)
        {
            List<Token> tokens;
            try
            {
                tokens = Lex(text);
            }
            catch (LexError e)
            {
                return new CheckResult(CheckOutcome.LexicalError, $"{e.Line}:{e.Column}: lexical error: {e.Message}", ImmutableArray<string>.Empty);
            }

            var parser = new Parser(_productions, tokens);
            var count = parser.Parse(new Reference(Start), 0).GetValueOrDefault(tokens.Count);
            if (count == 0)
            {
                var far = Math.Max(parser.Farthest, 0);
                var (got, line, column) = far < tokens.Count
                    ? (tokens[far].Kind == "code" ? "code block" : $"{tokens[far].Kind} '{tokens[far].Value}'", tokens[far].Line, tokens[far].Column)
                    : tokens.Count > 0 ? ("end of file", tokens[^1].EndLine, tokens[^1].EndColumn) : ("end of file", 1, 1);
                var expected = string.Join(", ", parser.Expected.OrderBy(e => e, StringComparer.Ordinal));
                return new CheckResult(CheckOutcome.SyntaxError, $"{line}:{column}: syntax error: got {got}; expected one of: {expected}", ImmutableArray<string>.Empty);
            }

            if (count == 1)
            {
                return new CheckResult(CheckOutcome.Ok, $"ok ({tokens.Count} tokens)", ImmutableArray<string>.Empty);
            }

            var ambiguities = parser.Ambiguities().Select(a =>
            {
                var (first, last) = (tokens[a.Start], tokens[a.End - 1]);
                var span = string.Join(" ", tokens.Skip(a.Start).Take(a.End - a.Start).Select(t => t.Kind == "code" ? "```...```" : t.Value));
                return $"{first.Line}:{first.Column}-{last.Line}:{last.Column}: {string.Join(", ", a.Productions)}: {span}";
            });
            return new CheckResult(
                CheckOutcome.Ambiguous,
                $"parses, but ambiguously ({(count >= CountCap ? ">=" : "")}{count} derivations)",
                ambiguities.ToImmutableArray());
        }

        // ------------------------------------------------------------ lexer

        /// <summary>A token. A layout token sits where the token before it ends, as the compiler reports it.</summary>
        private sealed record Token(string Kind, string Value, int Line, int Column, int EndLine, int EndColumn)
        {
            public Token Layout(string kind, string value) => new Token(kind, value, EndLine, EndColumn, EndLine, EndColumn);
        }

        private sealed class LexError : Exception
        {
            public LexError(string message, (int Line, int Column) at)
                : base(message)
            {
                (Line, Column) = at;
            }

            public int Line { get; }

            public int Column { get; }
        }

        /// <summary>Follows the Lexical grammar section, then inserts layout tokens.</summary>
        private List<Token> Lex(string text)
        {
            var lineStarts = new List<int> { 0 };
            for (var k = 0; k < text.Length; k++)
            {
                if (text[k] == '\n')
                {
                    lineStarts.Add(k + 1);
                }
            }

            (int Line, int Column) Where(int offset)
            {
                var index = lineStarts.BinarySearch(offset);
                var line = index >= 0 ? index : ~index - 1;
                return (line + 1, offset - lineStarts[line] + 1);
            }

            Token Make(string kind, string value, int start, int end)
            {
                var (line, column) = Where(start);
                var (endLine, endColumn) = Where(end);
                return new Token(kind, value, line, column, endLine, endColumn);
            }

            bool At(int offset, string s) => string.CompareOrdinal(text, offset, s, 0, s.Length) == 0;

            var tokens = new List<Token>();
            var i = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (char.IsWhiteSpace(c))
                {
                    i++;
                }
                else if (At(i, "//"))
                {
                    var end = text.IndexOf('\n', i);
                    i = end < 0 ? text.Length : end;
                }
                else if (At(i, "/*"))
                {
                    var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        throw new LexError("unterminated comment", Where(i));
                    }

                    i = end + 2;
                }
                else if (At(i, "```"))
                {
                    var start = i;
                    var lineEnd = text.IndexOf('\n', i);
                    if (lineEnd < 0)
                    {
                        throw new LexError("unterminated code block", Where(start));
                    }

                    var info = text.Substring(i + 3, lineEnd - i - 3).Trim();
                    if (info is not ("" or "csharp" or "cs"))
                    {
                        throw new LexError($"unexpected code block info string '{info}'", Where(i));
                    }

                    // The block runs to the first line holding only ```.
                    var k = lineEnd + 1;
                    while (true)
                    {
                        if (k >= text.Length)
                        {
                            throw new LexError("unterminated code block", Where(start));
                        }

                        var end = text.IndexOf('\n', k);
                        end = end < 0 ? text.Length : end;
                        if (text.Substring(k, end - k).Trim() == "```")
                        {
                            break;
                        }

                        k = end + 1;
                    }

                    i = text.IndexOf("```", k, StringComparison.Ordinal) + 3;
                    tokens.Add(Make("code", text.Substring(lineEnd + 1, k - lineEnd - 1), start, i));
                }
                else if (c == '`')
                {
                    var end = text.IndexOf('`', i + 1);
                    var lineEnd = text.IndexOf('\n', i);
                    if (end < 0 || (lineEnd >= 0 && end > lineEnd))
                    {
                        throw new LexError("unterminated inline code", Where(i));
                    }

                    tokens.Add(Make("inline", text.Substring(i + 1, end - i - 1), i, end + 1));
                    i = end + 1;
                }
                else if (c == '[' && tokens.Count > 0 && tokens[^1] is { Kind: "kw", Value: "add" })
                {
                    // AttributeCode: to the matching ']' on the line, past strings and nested brackets.
                    var j = i;
                    var depth = 0;
                    while (true)
                    {
                        if (j >= text.Length || text[j] == '\n')
                        {
                            throw new LexError("unterminated attribute", Where(i));
                        }

                        if (text[j] == '"')
                        {
                            j++;
                            while (j < text.Length && text[j] != '"' && text[j] != '\n')
                            {
                                j += text[j] == '\\' ? 2 : 1;
                            }
                        }
                        else if (text[j] == '[')
                        {
                            depth++;
                        }
                        else if (text[j] == ']' && --depth == 0)
                        {
                            break;
                        }

                        j++;
                    }

                    tokens.Add(Make("attribute", text.Substring(i + 1, j - i - 1), i, j + 1));
                    i = j + 1;
                }
                else if (c == '"')
                {
                    var j = i + 1;
                    while (true)
                    {
                        if (j >= text.Length || text[j] == '\n')
                        {
                            throw new LexError("unterminated string", Where(i));
                        }

                        if (text[j] == '\\')
                        {
                            if (j + 1 >= text.Length || "\"\\nt".IndexOf(text[j + 1]) < 0)
                            {
                                throw new LexError("invalid escape in string", Where(j));
                            }

                            j += 2;
                            continue;
                        }

                        if (text[j] == '"')
                        {
                            break;
                        }

                        j++;
                    }

                    tokens.Add(Make("string", text.Substring(i + 1, j - i - 1), i, j + 1));
                    i = j + 1;
                }
                else if (char.IsAsciiDigit(c))
                {
                    var j = i;
                    while (j < text.Length && char.IsAsciiDigit(text[j]))
                    {
                        j++;
                    }

                    tokens.Add(Make("int", text.Substring(i, j - i), i, j));
                    i = j;
                }
                else if (c == '@' || c == '_' || char.IsLetter(c))
                {
                    var j = c == '@' ? i + 1 : i;
                    if (j >= text.Length || !(text[j] == '_' || char.IsLetter(text[j])))
                    {
                        throw new LexError("invalid identifier", Where(i));
                    }

                    while (j < text.Length && (text[j] == '_' || char.IsLetterOrDigit(text[j])))
                    {
                        j++;
                    }

                    var word = text.Substring(i, j - i);
                    tokens.Add(c == '@' ? Make("ident", word.Substring(1), i, j)
                        : _keywords.Contains(word) ? Make("kw", word, i, j)
                        : Make("ident", word, i, j));
                    i = j;
                }
                else
                {
                    var punctuation = _punctuation.FirstOrDefault(p => At(i, p))
                        ?? throw new LexError($"unexpected character '{c}'", Where(i));
                    tokens.Add(Make("punct", punctuation, i, i + punctuation.Length));
                    i += punctuation.Length;
                }
            }

            return Layout(tokens, text, lineStarts);
        }

        /// <summary>Inserts NEWLINE, INDENT and DEDENT tokens, as the grammar's Layout section says.</summary>
        private static List<Token> Layout(List<Token> tokens, string text, List<int> lineStarts)
        {
            var result = new List<Token>();
            var indents = new Stack<int>(new[] { 0 });
            var depth = 0;
            Token? previous = null;
            foreach (var token in tokens)
            {
                if (previous != null && depth == 0 && token.Line > previous.EndLine)
                {
                    var whitespace = text.Substring(lineStarts[token.Line - 1], token.Column - 1);
                    if (whitespace.Contains('\t'))
                    {
                        throw new LexError("indent with spaces, not tabs", (token.Line, token.Column));
                    }

                    var indent = token.Column - 1;
                    if (indent > indents.Peek())
                    {
                        indents.Push(indent);
                        result.Add(previous.Layout("indent", "INDENT"));
                    }
                    else
                    {
                        while (indent < indents.Peek())
                        {
                            indents.Pop();
                            result.Add(previous.Layout("dedent", "DEDENT"));
                        }

                        if (indent != indents.Peek())
                        {
                            throw new LexError("indentation matches no enclosing line", (token.Line, token.Column));
                        }

                        result.Add(previous.Layout("newline", "NEWLINE"));
                    }
                }
                else if (previous == null && token.Column != 1)
                {
                    throw new LexError("the first line must not be indented", (token.Line, token.Column));
                }

                if (token is { Kind: "punct", Value: "(" })
                {
                    depth++;
                }
                else if (token is { Kind: "punct", Value: ")" })
                {
                    depth = Math.Max(0, depth - 1);
                }

                result.Add(token);
                previous = token;
            }

            while (indents.Count > 1)
            {
                indents.Pop();
                result.Add(previous!.Layout("dedent", "DEDENT"));
            }

            return result;
        }

        // ------------------------------------------------------------ parser

        /// <summary>
        /// Interprets the grammar over the tokens, counting derivations to detect
        /// ambiguity. Every parse returns the positions it can end at, each with its
        /// number of derivations. Productions are memoized by start position; the
        /// grammar has no left recursion.
        /// </summary>
        private sealed class Parser
        {
            private readonly ImmutableDictionary<string, GrammarNode> _productions;
            private readonly List<Token> _tokens;
            private readonly Dictionary<(string Name, int Start), Dictionary<int, int>> _memo = new();

            public Parser(ImmutableDictionary<string, GrammarNode> productions, List<Token> tokens)
            {
                _productions = productions;
                _tokens = tokens;
            }

            /// <summary>The farthest position where a token didn't match.</summary>
            public int Farthest { get; private set; } = -1;

            /// <summary>What would have matched at <see cref="Farthest"/>.</summary>
            public HashSet<string> Expected { get; } = new();

            private void Fail(int pos, string what)
            {
                if (pos > Farthest)
                {
                    Farthest = pos;
                    Expected.Clear();
                }

                if (pos == Farthest)
                {
                    Expected.Add(what);
                }
            }

            private static void AddCount(Dictionary<int, int> counts, int end, long count) =>
                counts[end] = (int)Math.Min(CountCap, counts.GetValueOrDefault(end) + count);

            /// <returns>End position → derivation count.</returns>
            public Dictionary<int, int> Parse(GrammarNode node, int pos)
            {
                var token = pos < _tokens.Count ? _tokens[pos] : null;
                switch (node)
                {
                    case Literal literal:
                        if (token is { Kind: "kw" or "punct" } && token.Value == literal.Text)
                        {
                            return new Dictionary<int, int> { [pos + 1] = 1 };
                        }

                        Fail(pos, $"'{literal.Text}'");
                        return new Dictionary<int, int>();

                    case Reference { Name: var name } when Terminals.TryGetValue(name, out var kind):
                        if (token != null && token.Kind == kind)
                        {
                            return new Dictionary<int, int> { [pos + 1] = 1 };
                        }

                        Fail(pos, name);
                        return new Dictionary<int, int>();

                    case Reference { Name: var name }:
                        if (!_memo.TryGetValue((name, pos), out var ends))
                        {
                            _memo[(name, pos)] = new Dictionary<int, int>();
                            ends = Parse(_productions[name], pos);
                            _memo[(name, pos)] = ends;
                        }

                        return ends;

                    case Alternatives alternatives:
                    {
                        var counts = new Dictionary<int, int>();
                        foreach (var option in alternatives.Options)
                        {
                            foreach (var (end, count) in Parse(option, pos))
                            {
                                AddCount(counts, end, count);
                            }
                        }

                        return counts;
                    }

                    case Sequence sequence:
                    {
                        var current = new Dictionary<int, int> { [pos] = 1 };
                        foreach (var item in sequence.Items)
                        {
                            var next = new Dictionary<int, int>();
                            foreach (var (at, count) in current)
                            {
                                foreach (var (end, count2) in Parse(item, at))
                                {
                                    AddCount(next, end, (long)count * count2);
                                }
                            }

                            current = next;
                            if (current.Count == 0)
                            {
                                break;
                            }
                        }

                        return current;
                    }

                    case Optional optional:
                    {
                        var counts = new Dictionary<int, int> { [pos] = 1 };
                        foreach (var (end, count) in Parse(optional.Item, pos))
                        {
                            AddCount(counts, end, count);
                        }

                        return counts;
                    }

                    case Repeat repeat:
                    {
                        var counts = new Dictionary<int, int>();
                        if (!repeat.AtLeastOnce)
                        {
                            counts[pos] = 1;
                        }

                        foreach (var (end, count) in Parse(repeat.Item, pos))
                        {
                            if (end > pos)
                            {
                                AddCount(counts, end, count);
                            }
                        }

                        // Extend from each end position in order: every way to reach a position
                        // comes from a smaller one, so its count is final when it's extended.
                        var done = new HashSet<int>();
                        while (true)
                        {
                            var pending = counts.Keys.Where(p => p > pos && !done.Contains(p)).ToList();
                            if (pending.Count == 0)
                            {
                                break;
                            }

                            var at = pending.Min();
                            done.Add(at);
                            foreach (var (end, count) in Parse(repeat.Item, at))
                            {
                                if (end > at)
                                {
                                    AddCount(counts, end, (long)counts[at] * count);
                                }
                            }
                        }

                        return counts;
                    }

                    case CharacterClass characterClass:
                        throw new GrammarException($"character class {characterClass.Text} in a syntactic production");
                }

                throw new InvalidOperationException("unreachable");
            }

            /// <summary>The smallest token spans with more than one derivation, and the productions that derive them.</summary>
            public IEnumerable<(int Start, int End, ImmutableArray<string> Productions)> Ambiguities()
            {
                var spans = _memo
                    .SelectMany(m => m.Value.Where(e => e.Value > 1).Select(e => (m.Key.Start, End: e.Key, m.Key.Name)))
                    .GroupBy(s => (s.Start, s.End))
                    .OrderBy(g => g.Key.End - g.Key.Start);
                var taken = new List<(int Start, int End)>();
                foreach (var span in spans)
                {
                    var (start, end) = span.Key;
                    if (taken.Any(t => t.Start >= start && t.End <= end))
                    {
                        continue;
                    }

                    taken.Add((start, end));
                    yield return (start, end, span.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal).ToImmutableArray());
                }
            }
        }
    }
}
