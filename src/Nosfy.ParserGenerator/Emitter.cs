using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace Nosfy.ParserGenerator
{
    /// <summary>
    /// Writes the token types for one [GeneratedLexer] class, and for a [GeneratedParser] class
    /// the parser as well: a predictive recursive-descent
    /// parser that looks up to k tokens ahead, one method per production. It never backtracks:
    /// the generator writes no parser for a grammar with a choice that k tokens don't decide.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The generator writes the <c>Token</c> the parser reads: a readonly struct of a
    /// <c>TokenKind</c>, the token's text and its span. A partial part of it can add members,
    /// and can change how a syntax error names a token. TokenKind has a member per named terminal,
    /// and Keyword and Punctuation for the literals the grammar quotes, which the generated
    /// <c>Keywords</c> and <c>Punctuation</c> list for the lexer.
    /// </para>
    /// <para>
    /// The parser builds a tree of <c>Node</c>s, one per production, with a <c>Leaf</c> for
    /// each token. Layout makes recovery possible: NEWLINE, INDENT and DEDENT end and start
    /// lines. A production that only ever starts a line is a place to recover. When it
    /// fails, the parser reports the error, skips to the end of the line and the lines
    /// indented under it, and keeps an <c>Error</c> node in its place.
    /// </para>
    /// </remarks>
    internal sealed class Emitter
    {
        private const string Newline = "NEWLINE";
        private const string Indent = "INDENT";
        private const string Dedent = "DEDENT";
        private const string EndOfLine = "the end of the line";

        private static readonly HashSet<string> LineStarts = new HashSet<string> { Newline, Indent, GrammarAnalysis.StartOfFile };
        private static readonly HashSet<string> LineEnds = new HashSet<string> { Newline, Dedent, GrammarAnalysis.EndOfFile };

        private readonly ParserGenerator.Target _target;
        private readonly string _start;
        private readonly GrammarFile _file;
        private readonly ImmutableArray<string> _productions;
        private readonly ImmutableHashSet<string> _terminals;
        private readonly ImmutableDictionary<string, string> _kinds;
        private readonly GrammarAnalysis _analysis;
        private readonly Views _views;
        private readonly Positions _positions;
        private readonly StringBuilder _out = new StringBuilder();
        private int _indent;
        private int _fresh;

        /// <summary>The productions that stand on a line of their own somewhere: where a misplaced line may come from.</summary>
        private readonly HashSet<string> _lineProductions = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The productions that stand on a line of their own in each production, in the order they first occur.</summary>
        private readonly Dictionary<string, List<string>> _lineTargets = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        /// <summary>The productions that start with a line of their own.</summary>
        private readonly HashSet<string> _startsWithLine = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The productions whose <c>Expected_</c> method the parser calls: what a syntax error says it expected where one starts.</summary>
        private readonly HashSet<string> _expected = new HashSet<string>(StringComparer.Ordinal);

        public Emitter(
            ParserGenerator.Target target,
            GrammarFile file,
            ImmutableArray<string> productions,
            ImmutableDictionary<string, string> kinds,
            GrammarAnalysis? analysis,
            Views? views)
        {
            _target = target;
            _file = file;
            _start = file.First!;
            _productions = productions;
            _terminals = kinds.Keys.ToImmutableHashSet();
            _kinds = kinds;
            // A lexer's target gets the token types alone, which need neither.
            _analysis = analysis!;
            _views = views!;
            _positions = analysis != null ? Positions.Build(file, productions, _terminals.Contains) : null!;
        }

        private string Token => _target.TokenType;

        /// <summary>
        /// The productions that stand on lines of their own in each production, which the
        /// parser recovers line by line. It reads the grammar as the parser code does, without
        /// writing it.
        /// </summary>
        public ImmutableDictionary<string, LineTargets> Lines()
        {
            var length = _out.Length;
            var fresh = _fresh;
            foreach (var production in _productions)
            {
                Production(production);
            }

            _out.Length = length;
            _fresh = fresh;
            return _lineTargets.ToImmutableDictionary(
                p => p.Key,
                p => new LineTargets(p.Value.ToImmutableArray(), _startsWithLine.Contains(p.Key)),
                StringComparer.Ordinal);
        }

        public string Emit()
        {
            Line("// <auto-generated/>");
            Line("#nullable enable");
            Line("#pragma warning disable");
            if (_target.Namespace != null)
            {
                Line($"namespace {_target.Namespace}");
                Open();
            }

            Line($"{_target.Modifiers} {_target.ClassName}");
            Open();
            Tokens();
            if (_target.IsParser)
            {
                TokenTests();
                Tree();
                Views();
                Runtime();
            }
            else if (_out.Length > 1 && _out[_out.Length - 1] == '\n' && _out[_out.Length - 2] == '\n')
            {
                // The token types end with a blank line, which the class's closing brace doesn't need.
                _out.Length--;
            }

            Close();

            if (_target.Namespace != null)
            {
                Close();
            }

            return _out.ToString();
        }

        // ------------------------------------------------------------ tokens

        /// <summary>The token kinds the generator always writes, besides one per named terminal.</summary>
        public static readonly ImmutableArray<string> FixedKinds = ImmutableArray.Create("EndOfFile", "Error", "Keyword", "Punctuation");

        /// <summary>The TokenKind member a named terminal is read as: NEWLINE, INDENT and DEDENT become Newline, Indent and Dedent.</summary>
        public static string KindName(string terminal) => terminal switch
        {
            Newline => "Newline",
            Indent => "Indent",
            Dedent => "Dedent",
            _ => terminal,
        };

        /// <summary>Whether a quoted literal is a keyword, like <c>'forbid'</c>, or punctuation, like <c>'('</c>.</summary>
        public static bool IsKeyword(string literal) =>
            literal.Length > 0
            && (char.IsLetter(literal[0]) || literal[0] == '_')
            && literal.All(c => char.IsLetterOrDigit(c) || c == '_');

        /// <summary>The literals the syntactic productions quote, in ordinal order.</summary>
        private IEnumerable<string> Literals() => _productions
            .SelectMany(p => LiteralsOf(_file.Productions[p]))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(l => l, StringComparer.Ordinal);

        private static IEnumerable<string> LiteralsOf(GrammarNode node) =>
            node is Literal literal ? new[] { literal.Text } : node.Children.SelectMany(LiteralsOf);

        /// <summary>
        /// TokenKind and Token, which a lexer for the grammar produces, and the keywords and
        /// punctuation it reads.
        /// </summary>
        private void Tokens()
        {
            var literals = Literals().ToList();
            var keywords = literals.Where(IsKeyword).ToList();
            var punctuation = literals.Where(l => !IsKeyword(l)).OrderByDescending(l => l.Length).ThenBy(l => l, StringComparer.Ordinal).ToList();
            var named = _kinds.Values.Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var layout = new[] { ("Newline", "the end of the line"), ("Indent", "an indented line"), ("Dedent", "the end of the line") };

            // The layout kinds' descriptions, each followed by the switch's indentation for the next arm.
            var describeLayout = string.Concat(layout
                .Where(l => named.Contains(l.Item1))
                .Select(l => $"TokenKind.{l.Item1} => \"{l.Item2}\",\n" + new string(' ', 8)));

            // A parser's grammar class can word the token itself (FoundLabel).
            var describeHook = _target.IsParser ? " The grammar's\n    /// <c>FoundLabel</c> can word it; this is the wording when that gives null." : "";
            var describeBody = _target.IsParser ? " => FoundLabel(this) ?? Kind switch" : " => Kind switch";

            Lines($$"""
                /// <summary>What a token is. A lexer for the grammar gives each token one of these.</summary>
                public enum TokenKind
                {
                    /// <summary>The end of the input. The token list ends with one.</summary>
                    EndOfFile,

                    /// <summary>Text the lexer couldn't read and has reported. A line with one gets no syntax error.</summary>
                    Error,

                    /// <summary>A word the grammar quotes, such as 'let': one of <see cref="Keywords"/>.</summary>
                    Keyword,

                    /// <summary>Punctuation the grammar quotes, such as '(': one of <see cref="Punctuation"/>.</summary>
                    Punctuation,
                """);
            _indent++;
            foreach (var kind in named)
            {
                var terminals = _kinds.Where(k => k.Value == kind).Select(k => k.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
                Line();
                var defined = terminals.Where(t => _file.Productions.ContainsKey(t)).ToList();
                Line(defined.Count > 0
                    ? $"/// <summary>A token the grammar reads as {string.Join(" or ", defined.Select(t => $"<c>{Escape(t + " ::= " + GrammarAnalysis.Render(_file.Productions[t]))}</c>"))}.</summary>"
                    : $"/// <summary>A token the grammar reads as {Escape(string.Join(" or ", terminals))}.</summary>");
                Remarks(string.Join("\n\n", terminals.Select(CommentOf).Where(c => c != null)));
                Line($"{kind},");
            }

            _indent--;
            Lines($$"""
                }

                /// <summary>A span of the input: where something starts, and how long it is.</summary>
                public readonly partial struct Span : global::System.IEquatable<Span>
                {
                    public Span(int start, int length)
                    {
                        Start = start;
                        Length = length;
                    }

                    /// <summary>Where the span starts in the input.</summary>
                    public int Start { get; }

                    /// <summary>How long the span is.</summary>
                    public int Length { get; }

                    /// <summary>Where the span ends in the input: the first position after it.</summary>
                    public int End => Start + Length;

                    /// <summary>The span from <paramref name="start"/> up to <paramref name="end"/>.</summary>
                    public static Span FromBounds(int start, int end) => new Span(start, end - start);

                    public bool Equals(Span other) => Start == other.Start && Length == other.Length;

                    public override bool Equals(object? obj) => obj is Span other && Equals(other);

                    public override int GetHashCode()
                    {
                        unchecked
                        {
                            return Start * 31 + Length;
                        }
                    }

                    public static bool operator ==(Span left, Span right) => left.Equals(right);

                    public static bool operator !=(Span left, Span right) => !left.Equals(right);

                    public override string ToString() => $"[{Start}..{End})";
                }

                /// <summary>A token of the input: what it is, its text, and where it is.</summary>
                public readonly partial struct Token : global::System.IEquatable<Token>
                {
                    private readonly string? _text;

                    public Token(TokenKind kind, string text, Span span)
                    {
                        Kind = kind;
                        _text = text;
                        Span = span;
                    }

                    public TokenKind Kind { get; }

                    /// <summary>The token's text. A keyword or punctuation token matches a quoted literal with this text. Empty in a default Token.</summary>
                    public string Text => _text ?? "";

                    /// <summary>Where the token is in the input.</summary>
                    public Span Span { get; }

                    /// <summary>Whether the token is of <paramref name="kind"/> and reads <paramref name="text"/>.</summary>
                    public bool Is(TokenKind kind, string text) => Kind == kind && Text == text;

                    /// <summary>Whether the token is the keyword <paramref name="text"/>.</summary>
                    public bool IsKeyword(string text) => Is(TokenKind.Keyword, text);

                    /// <summary>Whether the token is the punctuation <paramref name="text"/>.</summary>
                    public bool IsPunctuation(string text) => Is(TokenKind.Punctuation, text);

                    /// <summary>
                    /// The token as a syntax error names it: "Expected ..., found <i>this</i>".{{describeHook}}
                    /// </summary>
                    public string Describe(){{describeBody}}
                    {
                        TokenKind.EndOfFile => "the end of the input",
                        {{describeLayout}}TokenKind.Error or TokenKind.Keyword or TokenKind.Punctuation => $"'{Text}'",
                        _ => $"{Kind} '{Text}'",
                    };

                    public bool Equals(Token other) =>
                        Kind == other.Kind && Span == other.Span && string.Equals(Text, other.Text);

                    public override bool Equals(object? obj) => obj is Token other && Equals(other);

                    public override int GetHashCode()
                    {
                        unchecked
                        {
                            return (((int)Kind * 31) + Span.GetHashCode()) * 31 + Text.GetHashCode();
                        }
                    }

                    public static bool operator ==(Token left, Token right) => left.Equals(right);

                    public static bool operator !=(Token left, Token right) => !left.Equals(right);

                    public override string ToString() => $"{Kind} '{Text}' {Span}";
                }

                /// <summary>The words the grammar quotes, in ordinal order. A lexer reads these as keywords.</summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> Keywords { get; } = new string[] { {{string.Join(", ", keywords.Select(Quote))}} };

                /// <summary>The punctuation the grammar quotes, longest first, so that a lexer that tries them in order reads the longest.</summary>
                public static global::System.Collections.Generic.IReadOnlyList<string> Punctuation { get; } = new string[] { {{string.Join(", ", punctuation.Select(Quote))}} };

                private static readonly global::System.Collections.Generic.HashSet<string> KeywordSet = new global::System.Collections.Generic.HashSet<string>(Keywords, global::System.StringComparer.Ordinal);

                /// <summary>Whether <paramref name="word"/> is one of <see cref="Keywords"/>.</summary>
                public static bool IsKeyword(string word) => KeywordSet.Contains(word);

                """);
        }

        /// <summary>How the parser reads a token: its kind, its text, and whether it is a terminal.</summary>
        private void TokenTests()
        {
            Lines($$"""
                private static TokenKind KindOf(Token token) => token.Kind;

                private static string TextOf(Token token) => token.Text;

                private static string Describe(Token token) => token.Describe();

                private static bool IsEnd({{Token}} token) => KindOf(token) == TokenKind.EndOfFile;

                private static bool IsError({{Token}} token) => KindOf(token) == TokenKind.Error;

                /// <summary>Whether <paramref name="token"/> is <paramref name="terminal"/>: a quoted literal such as 'x', or a named terminal.</summary>
                private static bool Matches({{Token}} token, string terminal)
                {
                    switch (terminal)
                    {
                """);
            _indent += 2;
            foreach (var pair in _kinds.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                Line($"case {Quote(pair.Key)}: return KindOf(token) == TokenKind.{pair.Value};");
            }

            Lines("""
                default:
                    if (terminal.Length < 2 || terminal[0] != '\'')
                    {
                        return false;
                    }

                    var text = TextOf(token);
                    return (KindOf(token) == TokenKind.Keyword || KindOf(token) == TokenKind.Punctuation)
                        && terminal.Length == text.Length + 2
                        && string.CompareOrdinal(terminal, 1, text, 0, text.Length) == 0;
                """);
            _indent--;
            Line("}");
            _indent--;
            Line("}");
            Line();
        }

        // ------------------------------------------------------------ tree

        private void Tree()
        {
            Line("/// <summary>What a node is: a production of the grammar, or a line that failed to parse.</summary>");
            Line("public enum Kind");
            Open();
            Line("/// <summary>A line that failed to parse; its tokens are its children.</summary>");
            Line("Error,");
            Line("/// <summary>A line that parses as another line of the grammar, which is its child, but doesn't belong where it stands.</summary>");
            Line("Misplaced,");
            foreach (var production in _productions)
            {
                Line($"{production},");
            }

            Close();
            Line();
            Expectations();

            Lines($$"""
                /// <summary>A node or a token of the tree. The span leaves out layout tokens.</summary>
                public abstract class Element
                {
                    /// <summary>Where the element is in the input.</summary>
                    public abstract Span Span { get; }
                }

                /// <summary>A token, and the terminal it was read as; null in an error node.</summary>
                public sealed class Leaf : Element
                {
                    public Leaf({{Token}} token, string? terminal)
                    {
                        Token = token;
                        Terminal = terminal;
                    }

                    public {{Token}} Token { get; }

                    public string? Terminal { get; }

                    public override Span Span => Token.Span;

                    public override string ToString() => Describe(Token);
                }

                /// <summary>A production, with the tokens and productions it read, in order.</summary>
                public sealed class Node : Element
                {
                    private readonly Span _span;

                    public Node(Kind kind, global::System.Collections.Generic.IReadOnlyList<Element> children, Span span)
                    {
                        Kind = kind;
                        Children = children;
                        _span = span;
                    }

                    public Kind Kind { get; }

                    public global::System.Collections.Generic.IReadOnlyList<Element> Children { get; }

                    public override Span Span => _span;

                    /// <summary>The first child token read as <paramref name="terminal"/>.</summary>
                    public Leaf? Find(string terminal)
                    {
                        foreach (var child in Children)
                        {
                            if (child is Leaf leaf && leaf.Terminal == terminal)
                            {
                                return leaf;
                            }
                        }

                        return null;
                    }

                    /// <summary>The child tokens read as <paramref name="terminal"/>.</summary>
                    public global::System.Collections.Generic.IEnumerable<Leaf> FindAll(string terminal)
                    {
                        foreach (var child in Children)
                        {
                            if (child is Leaf leaf && leaf.Terminal == terminal)
                            {
                                yield return leaf;
                            }
                        }
                    }

                    /// <summary>The first child node of <paramref name="kind"/>.</summary>
                    public Node? First(Kind kind)
                    {
                        foreach (var child in Children)
                        {
                            if (child is Node node && node.Kind == kind)
                            {
                                return node;
                            }
                        }

                        return null;
                    }

                    /// <summary>Whether child <paramref name="index"/> is a token read as <paramref name="terminal"/>.</summary>
                    public bool HasLeaf(int index, string terminal) =>
                        index < Children.Count && Children[index] is Leaf leaf && leaf.Terminal == terminal;

                    /// <summary>Whether child <paramref name="index"/> is a node of <paramref name="kind"/>.</summary>
                    public bool HasNode(int index, Kind kind) =>
                        index < Children.Count && Children[index] is Node node && node.Kind == kind;

                    /// <summary>Whether the child tokens include tokens read as <paramref name="terminals"/>, one after another.</summary>
                    public bool HasRun(params string[] terminals)
                    {
                        for (var i = 0; i + terminals.Length <= Children.Count; i++)
                        {
                            var j = 0;
                            while (j < terminals.Length && Children[i + j] is Leaf leaf && leaf.Terminal == terminals[j])
                            {
                                j++;
                            }

                            if (j == terminals.Length)
                            {
                                return true;
                            }
                        }

                        return false;
                    }

                    /// <summary>The text of the tokens in the node, at any depth, a space between each two.</summary>
                    public string Words()
                    {
                        var words = new global::System.Collections.Generic.List<string>();
                        AddWords(this, words);
                        return string.Join(" ", words);
                    }

                    private static void AddWords(Element element, global::System.Collections.Generic.List<string> words)
                    {
                        if (element is Leaf leaf)
                        {
                            words.Add(leaf.Token.Text);
                        }
                        else if (element is Node node)
                        {
                            foreach (var child in node.Children)
                            {
                                AddWords(child, words);
                            }
                        }
                    }

                    /// <summary>The child nodes of <paramref name="kind"/>.</summary>
                    public global::System.Collections.Generic.IEnumerable<Node> Nodes(Kind kind)
                    {
                        foreach (var child in Children)
                        {
                            if (child is Node node && node.Kind == kind)
                            {
                                yield return node;
                            }
                        }
                    }

                    /// <summary>
                    /// The Error node where the parser stopped reading the node: its last child, or the
                    /// one the last child ends with. Null when the parser read the node to its end. An
                    /// Error in place of a line inside the node isn't where the node stopped.
                    /// </summary>
                    public Node? ErrorAtEnd() =>
                        Children.Count > 0 && Children[Children.Count - 1] is Node last
                            ? last.Kind == Kind.Error ? last : last.ErrorAtEnd()
                            : null;

                    /// <summary>
                    /// The nodes that stand on lines of their own among the children: each one after
                    /// NEWLINE or INDENT, or right after another such node, and the first child when
                    /// <paramref name="atStart"/>. A line whose node holds nothing but the Error or
                    /// Misplaced node the parser put in its place is that node.
                    /// </summary>
                    public global::System.Collections.Generic.IEnumerable<Node> Lines(bool atStart)
                    {
                        var line = atStart;
                        foreach (var child in Children)
                        {
                            if (child is Leaf leaf)
                            {
                                line = leaf.Terminal is "NEWLINE" or "INDENT";
                            }
                            else if (line && child is Node node)
                            {
                                yield return node.Children.Count == 1 && node.Children[0] is Node { Kind: Kind.Error or Kind.Misplaced } inner ? inner : node;
                            }
                        }
                    }

                    public override string ToString() => $"{Kind} {Span}";
                }

                /// <summary>A syntax error: "Expected ..., found ...", at a span of the text.</summary>
                public sealed class Diagnostic
                {
                    public Diagnostic(Span span, string message, Node node, int token, Position? at, string expected, string found, Diagnostic? inner = null)
                    {
                        Span = span;
                        Message = message;
                        Node = node;
                        Token = token;
                        At = at;
                        Expected = expected;
                        Found = found;
                        Inner = inner;
                    }

                    /// <summary>Where the error is in the input.</summary>
                    public Span Span { get; }

                    public string Message { get; }

                    /// <summary>The Error or Misplaced node the parser put where the parse failed.</summary>
                    public Node Node { get; }

                    /// <summary>The index of the token where the parse failed.</summary>
                    public int Token { get; }

                    /// <summary>The place in the grammar where the parse failed; null at the end of a line or the input.</summary>
                    public Position? At { get; }

                    /// <summary>What the parser expected at that token, in the words of the error's message.</summary>
                    public string Expected { get; }

                    /// <summary>The token the parser found there, in the words of the error's message.</summary>
                    public string Found { get; }

                    /// <summary>The nodes from the root to the one that holds <see cref="Node"/>, outermost first.</summary>
                    public global::System.Collections.Generic.IReadOnlyList<Node> Path { get; internal set; } = global::System.Array.Empty<Node>();

                    /// <summary>
                    /// For a line that reads as no line of the grammar: what is wrong with it read as the
                    /// line its first tokens start. Null when they start none.
                    /// </summary>
                    public Diagnostic? Inner { get; }

                    /// <summary>The error with what it expected in other words, and what it found.</summary>
                    public Diagnostic Expecting(string expected) =>
                        new Diagnostic(Span, $"Expected {expected}, found {Found}", Node, Token, At, expected, Found, Inner) { Path = Path };

                    /// <summary>The error with another message, at <paramref name="span"/>.</summary>
                    public Diagnostic With(Span span, string message) =>
                        new Diagnostic(span, message, Node, Token, At, Expected, Found, Inner) { Path = Path };

                    public override string ToString() => $"{Span}: {Message}";
                }

                /// <summary>The tree, and the syntax errors in the order of their position.</summary>
                public sealed class Result
                {
                    public Result(Node root, global::System.Collections.Generic.IReadOnlyList<Diagnostic> diagnostics)
                    {
                        Root = root;
                        Diagnostics = diagnostics;
                    }

                    public Node Root { get; }

                    public global::System.Collections.Generic.IReadOnlyList<Diagnostic> Diagnostics { get; }
                }

                /// <summary>
                /// Parses a whole input as {{_start}}. A line that fails becomes an Error node, and
                /// parsing goes on after it.
                /// </summary>
                public static Result Parse(global::System.Collections.Generic.IReadOnlyList<{{Token}}> tokens) => new Parser(tokens).Run();

                /// <summary>
                /// Decides whether the parser reports a misplaced line: one that reads as
                /// <paramref name="line"/> where <paramref name="within"/> doesn't allow it. The parser
                /// reports it unless this sets <paramref name="report"/> to false. The Misplaced node
                /// stays in the tree either way, for a later pass to read and report in its own words.
                /// </summary>
                static partial void ReportMisplaced(Kind within, Kind line, ref bool report);

                /// <summary>
                /// Rewords a syntax error once the tree is built, or drops it: the parser reports
                /// <paramref name="report"/>, which starts as <paramref name="error"/>, unless this
                /// sets it to null. <see cref="Diagnostic.Path"/> holds the nodes around the error.
                /// </summary>
                static partial void Reword(Diagnostic error, ref Diagnostic? report);

                """);
        }

        /// <summary>
        /// The places a syntax error can be about, the key that names what it expected there, and
        /// the two partial methods that word a syntax error.
        /// </summary>
        private void Expectations()
        {
            Line("/// <summary>A place in the grammar where the parser can report what it expected.</summary>");
            Line("public enum Position");
            Open();
            var first = true;
            foreach (var (name, summary) in _positions.Members)
            {
                if (!first)
                {
                    Line();
                }

                first = false;
                Line($"/// <summary>{Escape(summary)}</summary>");
                Line($"{name},");
            }

            Close();
            Line();
            Lines("""
                /// <summary>
                /// What a syntax error expected: a place in the grammar, a production, or a kind of
                /// token. <see cref="ExpectedLabel"/> words it.
                /// </summary>
                public union Expectation(Position, Kind, TokenKind);

                /// <summary>
                /// The words a syntax error uses for what it expected at <paramref name="at"/>, or null
                /// to keep the generator's wording. The parser asks with the most specific key first: the
                /// place, then the production or the kind of token expected there.
                /// </summary>
                private static partial string? ExpectedLabel(Expectation at);

                /// <summary>
                /// The words a syntax error uses for the token it found, or null to keep the generator's
                /// wording.
                /// </summary>
                private static partial string? FoundLabel(Token token);

                """);
        }

        // ------------------------------------------------------------ typed views

        /// <summary>
        /// The class's own name, written in full before the types a view names: a view's members,
        /// such as a Kind property, then can't hide them.
        /// </summary>
        private string Q => "global::" + (_target.Namespace != null ? _target.Namespace + "." : "") + _target.ClassName + ".";

        /// <summary>A typed token per terminal, and a view per production, with the enums and unions its shape gives it.</summary>
        private void Views()
        {
            foreach (var terminal in _views.Tokens)
            {
                TypedToken(terminal);
            }

            foreach (var production in _productions)
            {
                var text = Escape(GrammarAnalysis.Render(_file.Productions[production]));
                switch (_views.Shapes[production])
                {
                    case KeywordShape keywords:
                        KeywordView(production, keywords, text);
                        break;
                    case CaseShape cases:
                        CaseView(production, cases, text);
                        break;
                    case FieldShape fields:
                        FieldView(production, fields, $"A {production} node: <c>{text}</c>", from: true, RemarksOf(production, optionViews: false));
                        break;
                }
            }

            SyntaxUnion();
        }

        private void TypedToken(string terminal)
        {
            var type = Nosfy.ParserGenerator.Views.TokenType(terminal);
            Lines($$"""
                /// <summary>
                /// A token read as {{terminal}}. The class is partial, so that a language can add to it,
                /// such as the value its text stands for.
                /// </summary>
                """);
            Remarks(CommentOf(terminal));
            Lines($$"""
                public sealed partial class {{type}}
                {
                    /// <summary>A view of <paramref name="leaf"/>, a token read as {{terminal}}.</summary>
                    public {{type}}(Leaf leaf) => Leaf = leaf;

                    /// <summary>The leaf in the tree that holds the token.</summary>
                    public Leaf Leaf { get; }

                    /// <summary>The token.</summary>
                    public {{Token}} Token => Leaf.Token;

                    /// <summary>The token's text.</summary>
                    public string Text => Leaf.Token.Text;

                    /// <summary>Where the token is in the input.</summary>
                    public Span Span => Leaf.Token.Span;

                    public override string ToString() => Text;
                }

                """);
        }

        /// <summary>The comment after a production in the grammar, or null.</summary>
        private string? CommentOf(string production) =>
            _file.Comments != null && _file.Comments.TryGetValue(production, out var comment) ? comment : null;

        /// <summary>
        /// The production's comment, then the comments of its options that have no view of their
        /// own, each after the option.
        /// </summary>
        private string? RemarksOf(string production, bool optionViews)
        {
            var parts = new List<string>();
            if (CommentOf(production) is { } comment)
            {
                parts.Add(comment);
            }

            if (_file.Productions[production].Value is Alternatives { Comments.IsDefault: false } alternatives)
            {
                for (var i = 0; i < alternatives.Options.Length; i++)
                {
                    var hasView = optionViews && alternatives.Options[i].Value is not Reference;
                    if (alternatives.Comments[i] is { } note && !hasView)
                    {
                        parts.Add(GrammarAnalysis.Render(alternatives.Options[i]) + ": " + note);
                    }
                }
            }

            return parts.Count > 0 ? string.Join("\n\n", parts) : null;
        }

        /// <summary>The comment of the option of <paramref name="production"/> whose text is <paramref name="text"/>, or null.</summary>
        private string? OptionComment(string production, string text) =>
            _file.Productions[production].Value is Alternatives { Comments.IsDefault: false } alternatives
                ? alternatives.Options.Select((o, i) => (o, i)).Where(x => GrammarAnalysis.Render(x.o) == text).Select(x => alternatives.Comments[x.i]).FirstOrDefault()
                : null;

        /// <summary>A comment from the grammar, as the remarks of the member that follows.</summary>
        private void Remarks(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            Line("/// <remarks>");
            foreach (var line in text!.Split('\n'))
            {
                Line(("/// " + Escape(line)).TrimEnd());
            }

            Line("/// </remarks>");
        }

        /// <summary>The start of a view class: its node, and a From for a production's own view.</summary>
        private void ViewHeader(string type, string production, string summary, string? kind, string? remarks)
        {
            Line($"/// <summary>{summary}</summary>");
            Remarks(remarks);
            Line($"public sealed partial class {type}");
            Open();
            Line($"/// <summary>A view of <paramref name=\"node\"/>, a {production} node.</summary>");
            Line($"public {type}({Q}Node node) => Node = node;");
            Line();
            Line("/// <summary>The node the view reads.</summary>");
            Line($"public {Q}Node Node {{ get; }}");
            if (kind != null)
            {
                Line();
                Line($"/// <summary>The view of <paramref name=\"element\"/> when it is a {kind} node; otherwise null.</summary>");
                Line($"public static {type}? From({Q}Element? element) => element is {Q}Node {{ Kind: {Q}Kind.{kind} }} node ? new {type}(node) : null;");
            }
        }

        /// <summary>A choice of keywords: the view's Value, and the enum.</summary>
        private void KeywordView(string production, KeywordShape shape, string text)
        {
            var type = Q + shape.Enum;
            ViewHeader(production + "Syntax", production, $"A {production} node: <c>{text}</c>", production, CommentOf(production));
            Line();
            Line("/// <summary>The keyword the node holds.</summary>");
            Line($"public {type} Value => Read(Node);");
            Line();
            Line($"/// <summary>The keyword a {production} node holds.</summary>");
            Line($"public static {type} Read({Q}Node node)");
            Open();
            Line("switch (node.Words())");
            Open();
            foreach (var keyword in shape.Keywords)
            {
                Line($"case {Quote(string.Join(" ", keyword.Words))}: return {type}.{keyword.Name};");
            }

            Line($"default: throw new global::System.InvalidOperationException({Quote($"A {production} node holds no keyword of {production}: ")} + node.Words());");
            Close();
            Close();
            Close();
            Line();
            Line($"/// <summary>The keywords of {production}: <c>{text}</c></summary>");
            Line($"public enum {shape.Enum}");
            Open();
            foreach (var keyword in shape.Keywords)
            {
                Line($"/// <summary><c>{Escape(Words(keyword))}</c></summary>");
                Remarks(OptionComment(production, Words(keyword)));
                Line($"{keyword.Name},");
            }

            Close();
            Line();
        }

        /// <summary>A choice of named options: the view's Choice, the union, and a view per option that has its own.</summary>
        private void CaseView(string production, CaseShape shape, string text)
        {
            ViewHeader(production + "Syntax", production, $"A {production} node: <c>{text}</c>", production, RemarksOf(production, optionViews: true));
            Line();
            Line("/// <summary>The option this node holds. Null when the parser put an Error or Misplaced node in its place.</summary>");
            Line($"public {Q}{shape.Union}? Choice");
            Open();
            Line("get");
            Open();

            // A node of an option starts with the option's tokens and nodes; the longest test goes first.
            foreach (var option in shape.Cases.OrderByDescending(c => c.Test.Length))
            {
                var test = string.Join(" && ", option.Test.Select((t, i) =>
                    t.StartsWith("'", StringComparison.Ordinal) || IsTerminal(t) ? $"Node.HasLeaf({i}, {Quote(t)})" : $"Node.HasNode({i}, {Q}Kind.{t})"));
                var value = option.View is { } view ? $"new {Q}{view.Type}(Node)"
                    : IsTerminal(option.Target!) ? $"new {Q}{Nosfy.ParserGenerator.Views.TokenType(option.Target!)}(({Q}Leaf)Node.Children[0])"
                    : _views.Shapes[option.Target!] is KeywordShape ? $"{Q}{option.Target}Syntax.Read(({Q}Node)Node.Children[0])"
                    : $"new {Q}{option.Target}Syntax(({Q}Node)Node.Children[0])";
                Line($"if ({(test.Length == 0 ? "true" : test)})");
                Open();
                Line($"return new {Q}{shape.Union}({value});");
                Close();
                Line();
            }

            Line("return null;");
            Close();
            Close();
            Close();
            Line();
            Line($"/// <summary>The option a {production} node holds: <c>{text}</c></summary>");
            Line($"public union {shape.Union}({string.Join(", ", shape.Cases.Select(c => c.View?.Type ?? _views.FieldType(c.Target!)))});");
            Line();
            foreach (var option in shape.Cases.Where(c => c.View != null))
            {
                FieldView(production, option.View!, $"A {production} node of the option <c>{Escape(option.Text)}</c>.", from: false, OptionComment(production, option.Text));
            }
        }

        /// <summary>A view with a property per field, a Kind, and a bool per optional keyword.</summary>
        private void FieldView(string production, FieldShape shape, string summary, bool from, string? remarks)
        {
            ViewHeader(shape.Type, production, summary, from ? production : null, remarks);
            foreach (var field in shape.Fields)
            {
                Line();
                FieldSummary(production, shape, field);
                FieldProperty(field);
            }

            if (shape.Kind is { } kind)
            {
                Line();
                Line("/// <summary>The keyword of the choice in the node.</summary>");
                Line($"public {Q}{kind.Enum}? Kind =>");
                _indent++;

                // The longest first, so that 'site' 'type' isn't read as 'site'.
                foreach (var keyword in kind.Keywords.OrderByDescending(k => k.Words.Length))
                {
                    Line($"Node.HasRun({string.Join(", ", keyword.Words.Select(w => Quote($"'{w}'")))}) ? {Q}{kind.Enum}.{keyword.Name} :");
                }

                Line("null;");
                _indent--;
            }

            foreach (var flag in shape.Flags)
            {
                Line();
                Line($"/// <summary>Whether the node holds {Escape(flag.Terminal)}.</summary>");
                Line($"public bool {flag.Name} => Node.HasRun({Quote(flag.Terminal)});");
            }

            if (shape.Lines is { } lines)
            {
                Line();
                Line($"/// <summary>The node's lines in order: {LineNames(lines)}, and the Error and Misplaced nodes the parser put in place of a line.</summary>");
                Line($"public global::System.Collections.Generic.IReadOnlyList<{Q}{lines.Union}> {Nosfy.ParserGenerator.Views.LinesProperty} => {Q}{lines.Union}.Read(Node);");
            }

            Close();
            Line();
            if (shape.Lines is { } list)
            {
                LineUnion(production, list);
            }

            if (shape.Kind is { } group)
            {
                Line($"/// <summary>The keywords of the choice in a {production} node: <c>{Escape(string.Join(" | ", group.Keywords.Select(Words)))}</c></summary>");
                Line($"public enum {group.Enum}");
                Open();
                foreach (var keyword in group.Keywords)
                {
                    Line($"/// <summary><c>{Escape(Words(keyword))}</c></summary>");
                    Line($"{keyword.Name},");
                }

                Close();
                Line();
            }
        }

        private static string LineNames(LineList lines) => string.Join(", ", lines.Targets);

        /// <summary>The union of a line of a production's node, and its Read, which lists a node's lines.</summary>
        private void LineUnion(string production, LineList lines)
        {
            var union = Q + lines.Union;
            var cases = lines.Targets.Select(t => Q + _views.FieldType(t)).Concat(new[] { Q + "ErrorSyntax", Q + "MisplacedSyntax" });
            Line($"/// <summary>A line of a {production} node: {LineNames(lines)}, or the Error or Misplaced node the parser put in its place.</summary>");
            Line($"public union {lines.Union}({string.Join(", ", cases)})");
            Open();
            Line($"/// <summary>The lines of a {production} node, in order.</summary>");
            Line($"public static global::System.Collections.Generic.IReadOnlyList<{union}> Read({Q}Node node)");
            Open();
            Line($"var lines = new global::System.Collections.Generic.List<{union}>();");
            Line($"foreach (var line in node.Lines({(lines.AtStart ? "true" : "false")}))");
            Open();
            Line("switch (line.Kind)");
            Open();
            foreach (var (kind, view) in lines.Targets
                .Select(t => (t, _views.Shapes[t] is KeywordShape ? $"{Q}{t}Syntax.Read(line)" : $"new {Q}{t}Syntax(line)"))
                .Concat(new[] { ("Error", $"new {Q}ErrorSyntax(line)"), ("Misplaced", $"new {Q}MisplacedSyntax(line)") }))
            {
                Line($"case {Q}Kind.{kind}:");
                _indent++;
                Line($"lines.Add(new {union}({view}));");
                Line("break;");
                _indent--;
            }

            Close();
            Close();
            Line();
            Line("return lines;");
            Close();
            Close();
            Line();
        }

        /// <summary>Where a field's production or terminal stands in the view's expression, each place marked with a <c>^</c>.</summary>
        private void FieldSummary(string production, FieldShape shape, Field field)
        {
            var items = new HashSet<object>(Descendants(shape.Node).Where(n => n.Value is Reference r && r.Name == field.Target).Select(n => n.Value!), GrammarAnalysis.ReferenceComparer.Instance);
            var quote = Escape(Positions.Quote(production, _file.Productions[production], n => n.Value is { } value && items.Contains(value)));
            Line(field.Many
                ? $"/// <summary>Each {field.Target} at a ^ in <c>{quote}</c>, in order.</summary>"
                : $"/// <summary>The {field.Target} at the ^ in <c>{quote}</c>. Null when the parser stopped before it.</summary>");
        }

        private static IEnumerable<GrammarNode> Descendants(GrammarNode node) =>
            new[] { node }.Concat(node.Children.SelectMany(Descendants));

        /// <summary>
        /// The property for a production or terminal the view reads: a token, an enum or a view,
        /// or a list of them. A single one is null when the node lacks it, which the parser
        /// leaves so only in a node it recovered.
        /// </summary>
        private void FieldProperty(Field field)
        {
            var type = Q + _views.FieldType(field.Target);
            const string List = "global::System.Collections.Generic.IReadOnlyList";
            const string Linq = "global::System.Linq.Enumerable";
            if (IsTerminal(field.Target))
            {
                Line(field.Many
                    ? $"public {List}<{type}> {field.Name} => {Linq}.ToList({Linq}.Select(Node.FindAll({Quote(field.Target)}), leaf => new {type}(leaf)));"
                    : $"public {type}? {field.Name} => Node.Find({Quote(field.Target)}) is {{ }} leaf ? new {type}(leaf) : null;");
                return;
            }

            var make = _views.Shapes[field.Target] is KeywordShape ? $"{Q}{field.Target}Syntax.Read(n)" : $"new {type}(n)";
            Line(field.Many
                ? $"public {List}<{type}> {field.Name} => {Linq}.ToList({Linq}.Select(Node.Nodes({Q}Kind.{field.Target}), n => {make}));"
                : $"public {type}? {field.Name} => Node.First({Q}Kind.{field.Target}) is {{ }} n ? {make} : null;");
        }

        private static string Words(Keyword keyword) => string.Join(" ", keyword.Words.Select(w => $"'{w}'"));

        /// <summary>
        /// Views of the Error and Misplaced nodes the parser makes, and a union
        /// of every view, so that a switch over any node can cover every kind.
        /// </summary>
        private void SyntaxUnion()
        {
            var views = new[] { "Error", "Misplaced" }.Concat(_productions).Select(p => p + "Syntax").ToList();
            Lines($$"""
                /// <summary>
                /// An Error node: where the parser stopped reading a line, with the tokens it skipped.
                /// It stands in place of the line, or at the end of the nodes the line had read.
                /// </summary>
                public sealed class ErrorSyntax
                {
                    /// <summary>A view of <paramref name="node"/>, an Error node.</summary>
                    public ErrorSyntax(Node node) => Node = node;

                    /// <summary>The node the view reads.</summary>
                    public Node Node { get; }

                    /// <summary>The view of <paramref name="element"/> when it is an Error node; otherwise null.</summary>
                    public static ErrorSyntax? From(Element? element) => element is Node { Kind: Kind.Error } node ? new ErrorSyntax(node) : null;

                    /// <summary>The tokens the parser skipped.</summary>
                    public global::System.Collections.Generic.IEnumerable<Leaf> Tokens => global::System.Linq.Enumerable.OfType<Leaf>(Node.Children);
                }

                /// <summary>A Misplaced node: a line that reads as another line of the grammar, which doesn't belong where it stands.</summary>
                public sealed class MisplacedSyntax
                {
                    /// <summary>A view of <paramref name="node"/>, a Misplaced node.</summary>
                    public MisplacedSyntax(Node node) => Node = node;

                    /// <summary>The node the view reads.</summary>
                    public Node Node { get; }

                    /// <summary>The view of <paramref name="element"/> when it is a Misplaced node; otherwise null.</summary>
                    public static MisplacedSyntax? From(Element? element) => element is Node { Kind: Kind.Misplaced } node ? new MisplacedSyntax(node) : null;

                    /// <summary>The line, read as the line of the grammar it is.</summary>
                    public Syntax Line => Syntax.From(global::System.Linq.Enumerable.First(global::System.Linq.Enumerable.OfType<Node>(Node.Children)));
                }

                /// <summary>The view of any node: one per production, and Error and Misplaced.</summary>
                public union Syntax({{string.Join(", ", views)}})
                {
                    /// <summary>The view of <paramref name="node"/>, by its kind.</summary>
                    public static Syntax From(Node node)
                    {
                        switch (node.Kind)
                        {
                """);
            _indent += 3;
            foreach (var view in views)
            {
                var kind = view.Substring(0, view.Length - "Syntax".Length);
                Line($"case Kind.{kind}: return new Syntax(new {view}(node));");
            }

            Line("default: throw new global::System.ArgumentOutOfRangeException(nameof(node), node.Kind, null);");
            _indent--;
            Line("}");
            _indent--;
            Line("}");
            _indent--;
            Line("}");
            Line();
        }

        // ------------------------------------------------------------ parser

        private void Runtime()
        {
            Lines($$"""
                /// <summary>A syntax error that abandons the line: what was expected at a token.</summary>
                private sealed class Failure : global::System.Exception
                {
                    public Failure(int index, Position? at, string expected)
                    {
                        Index = index;
                        At = at;
                        Expected = expected;
                    }

                    public int Index { get; }

                    /// <summary>The place in the grammar where the parse failed.</summary>
                    public Position? At { get; }

                    /// <summary>What was expected, in the words of the error's message.</summary>
                    public string Expected { get; set; }

                    /// <summary>
                    /// The productions the failure abandons, innermost first, as it passes out of them:
                    /// what each had read, which recovery keeps.
                    /// </summary>
                    public global::System.Collections.Generic.List<Frame> Frames { get; } = new global::System.Collections.Generic.List<Frame>();
                }

                /// <summary>A production a failure abandoned: its kind, what it had read, and where it started.</summary>
                private sealed class Frame
                {
                    public Frame(Kind kind, global::System.Collections.Generic.List<Element> children, int from)
                    {
                        Kind = kind;
                        Children = children;
                        From = from;
                    }

                    public Kind Kind { get; }

                    public global::System.Collections.Generic.List<Element> Children { get; }

                    public int From { get; }
                }

                private sealed class Parser
                {
                    private const string EndOfLine = "{{EndOfLine}}";
                    private readonly global::System.Collections.Generic.IReadOnlyList<{{Token}}> _tokens;
                    private readonly global::System.Collections.Generic.List<Diagnostic> _diagnostics = new global::System.Collections.Generic.List<Diagnostic>();
                    private int _pos;
                    private int _depth;

                    /// <summary>Where the last recovery stopped: a failure there follows from the last one, and isn't reported.</summary>
                    private int _quiet = -1;

                    public Parser(global::System.Collections.Generic.IReadOnlyList<{{Token}}> tokens) => _tokens = tokens;

                    public Result Run()
                    {
                        var children = new global::System.Collections.Generic.List<Element>();
                        Start(children);

                        // A line the input can't go on with is reported and skipped, and the input is
                        // read on after it, from the start: before anything is read, a line that can't
                        // start it; after, a line it can't take.
                        while (!IsEnd(Peek(0)))
                        {
                            var at = _pos;
                            Recover(new Failure(_pos, null, at == 0 ? Join(static labels => Expected_{{_start}}(labels, null)) : TokenLabel("{{GrammarAnalysis.EndOfFile}}")), children, _pos, children.Count, 0, Kind.{{_start}});
                            if (!At(0, "{{Newline}}"))
                            {
                                if (_pos == at)
                                {
                                    Skip(-1);
                                    children.Add(Make(Kind.Error, Tokens(at), at));
                                }

                                continue;
                            }

                            children.Add(new Leaf(Advance(), "{{Newline}}"));
                            Start(children);
                        }

                        // The input's parts, and the lines between them, are one node.
                        var parts = new global::System.Collections.Generic.List<Element>();
                        foreach (var child in children)
                        {
                            if (child is Node { Kind: Kind.{{_start}} } part)
                            {
                                parts.AddRange(part.Children);
                            }
                            else
                            {
                                parts.Add(child);
                            }
                        }

                        var root = Make(Kind.{{_start}}, parts, 0);
                        var diagnostics = new global::System.Collections.Generic.List<Diagnostic>();
                        foreach (var error in _diagnostics)
                        {
                            var path = new global::System.Collections.Generic.List<Node>();
                            Find(root, error.Node, path);
                            error.Path = path;
                            var report = (Diagnostic?)error;
                            Reword(error, ref report);
                            if (report != null)
                            {
                                diagnostics.Add(report);
                            }
                        }

                        diagnostics.Sort((a, b) => a.Span.Start.CompareTo(b.Span.Start));
                        return new Result(root, diagnostics);
                    }

                    /// <summary>Parses {{_start}} from the current token; a line that fails is recovered at the top level.</summary>
                    private void Start(global::System.Collections.Generic.List<Element> children)
                    {
                        var from = _pos;
                        var mark = children.Count;
                        try
                        {
                            Parse_{{_start}}(children, null);
                        }
                        catch (Failure failure)
                        {
                            Recover(failure, children, from, mark, 0, Kind.{{_start}});
                        }
                    }

                    /// <summary>Adds the nodes from <paramref name="at"/> to the one that holds <paramref name="node"/> to <paramref name="path"/>.</summary>
                    private static bool Find(Node at, Node node, global::System.Collections.Generic.List<Node> path)
                    {
                        if (at == node)
                        {
                            return true;
                        }

                        path.Add(at);
                        foreach (var child in at.Children)
                        {
                            if (child is Node inner && Find(inner, node, path))
                            {
                                return true;
                            }
                        }

                        path.RemoveAt(path.Count - 1);
                        return false;
                    }

                    private {{Token}} Peek(int k) => _tokens[global::System.Math.Min(_pos + k, _tokens.Count - 1)];

                    private bool At(int k, string terminal) =>
                        terminal == "{{GrammarAnalysis.EndOfFile}}" ? IsEnd(Peek(k)) : Matches(Peek(k), terminal);

                    private static bool IsLayout({{Token}} token) =>
                        IsEnd(token) || Matches(token, "{{Newline}}") || Matches(token, "{{Indent}}") || Matches(token, "{{Dedent}}");

                    private {{Token}} Advance()
                    {
                        var token = _tokens[_pos];
                        if (IsEnd(token))
                        {
                            return token;
                        }

                        _pos++;
                        if (Matches(token, "{{Indent}}"))
                        {
                            _depth++;
                        }
                        else if (Matches(token, "{{Dedent}}"))
                        {
                            _depth--;
                        }

                        return token;
                    }

                    /// <param name="at">The place in the grammar the token stands.</param>
                    /// <param name="atEnd">What was expected instead, when a block or the file ends here.</param>
                    private void Expect(global::System.Collections.Generic.List<Element> into, string terminal, Position at, global::System.Action<global::System.Collections.Generic.List<string>>? atEnd = null)
                    {
                        if (!At(0, terminal))
                        {
                            if (atEnd != null && (At(0, "{{Dedent}}") || IsEnd(Peek(0))) && Join(atEnd, after: true) is { } end)
                            {
                                throw new Failure(_pos, at, end);
                            }

                            // An indented line belongs after the end of this one.
                            throw new Failure(_pos, at, terminal == "{{Indent}}" && !IsLayout(Peek(0)) ? EndOfLine : Label(at, terminal));
                        }

                        into.Add(new Leaf(Advance(), terminal));
                    }

                    /// <summary>A line ends here, or the rest of it is a mistake.</summary>
                    private void ExpectEndOfLine()
                    {
                        if (!(At(0, "{{Newline}}") || At(0, "{{Dedent}}") || IsEnd(Peek(0))))
                        {
                            throw new Failure(_pos, null, EndOfLine);
                        }
                    }

                    /// <summary>The end of the last token before <paramref name="index"/>, layout aside: where a missing token is reported.</summary>
                    private int EndOfPrevious(int index)
                    {
                        for (var i = index - 1; i >= 0; i--)
                        {
                            if (!IsLayout(_tokens[i]))
                            {
                                return _tokens[i].Span.End;
                            }
                        }

                        return 0;
                    }

                    /// <summary>A node of the tokens from <paramref name="from"/> on; its span leaves out layout.</summary>
                    private Node Make(Kind kind, global::System.Collections.Generic.List<Element> children, int from)
                    {
                        int? start = null;
                        var end = 0;
                        for (var i = from; i < _pos; i++)
                        {
                            if (!IsLayout(_tokens[i]))
                            {
                                start ??= _tokens[i].Span.Start;
                                end = _tokens[i].Span.End;
                            }
                        }

                        return new Node(kind, children, start is { } s ? Span.FromBounds(s, end) : new Span(EndOfPrevious(from), 0));
                    }

                    /// <summary>
                    /// Skips to the end of the line at <paramref name="depth"/>, past the lines indented
                    /// under it: to a NEWLINE or DEDENT at that depth. A depth of -1 skips to the end of the file.
                    /// </summary>
                    private void Skip(int depth)
                    {
                        while (!IsEnd(Peek(0)) && _depth >= depth)
                        {
                            if (_depth == depth && (At(0, "{{Newline}}") || At(0, "{{Dedent}}")))
                            {
                                return;
                            }

                            Advance();
                        }
                    }

                    /// <summary>Leaves for the tokens from <paramref name="from"/> to the current one.</summary>
                    private global::System.Collections.Generic.List<Element> Tokens(int from)
                    {
                        var tokens = new global::System.Collections.Generic.List<Element>();
                        for (var i = from; i < _pos; i++)
                        {
                            tokens.Add(new Leaf(_tokens[i], null));
                        }

                        return tokens;
                    }

                    private static int CountTokens(Element element)
                    {
                        if (element is Node node)
                        {
                            var count = 0;
                            foreach (var child in node.Children)
                            {
                                count += CountTokens(child);
                            }

                            return count;
                        }

                        return 1;
                    }

                    /// <summary>
                    /// Reports a failed line and puts a node in place of what it had read: a Misplaced
                    /// node when the line reads as another line of the grammar, or else an Error node
                    /// of its tokens, to the end of the line and the lines indented under it.
                    /// </summary>
                    /// <param name="within">The production whose line failed.</param>
                    /// <returns>Whether the line was misplaced.</returns>
                    private bool Recover(Failure failure, global::System.Collections.Generic.List<Element> into, int from, int mark, int depth, Kind within)
                    {
                        if (_trying > 0)
                        {
                            // A line tried in another place reads cleanly or not at all.
                            throw failure;
                        }

                        var quiet = _quiet;
                        var read = into.GetRange(mark, into.Count - mark);
                        into.RemoveRange(mark, into.Count - mark);

                        // The errors reported while the line was read: everything after its start is in it.
                        var reported = 0;
                        while (reported < _diagnostics.Count && _diagnostics[_diagnostics.Count - 1 - reported].Token >= from)
                        {
                            reported++;
                        }

                        _attempt = null;
                        var node = Misplaced(from, depth < 0 ? 0 : depth);
                        var misplaced = node != null;
                        var attempt = _attempt;
                        if (node == null)
                        {
                            // What the line read stays, in the productions it read it as, with an Error
                            // node of the rest of the line where they stopped. One error is enough for it.
                            var start = from + CountTokens(failure);
                            foreach (var element in read)
                            {
                                start += CountTokens(element);
                            }

                            Skip(depth);
                            node = Make(Kind.Error, Tokens(start), start);
                            into.AddRange(read);
                            into.Add(Unwound(failure, node) ?? node);
                            if (reported > 0)
                            {
                                quiet = failure.Index;
                            }
                        }
                        else
                        {
                            // The line reads as another: what reading it as this one reported doesn't hold.
                            _diagnostics.RemoveRange(_diagnostics.Count - reported, reported);
                            into.Add(node);
                        }

                        var report = true;
                        if (misplaced && node.Children.Count > 0 && node.Children[0] is Node line)
                        {
                            ReportMisplaced(within, line.Kind, ref report);
                        }

                        var inner = !misplaced && attempt != null ? Diagnose(attempt, from, node, -1, null) : null;
                        if (report)
                        {
                            Report(failure, from, node, quiet, inner);
                        }

                        _quiet = _pos;
                        return misplaced;
                    }

                    /// <summary>
                    /// Reports a failure in the first part of a line, or in an indented block, and skips
                    /// the rest of it: to the block indented under the line, or to the block's end.
                    /// What the part had read stays, in the productions it read it as; an Error node
                    /// holds the tokens skipped, where they stopped.
                    /// </summary>
                    private void RecoverPart(Failure failure, global::System.Collections.Generic.List<Element> into, int from, int mark, int depth, bool block)
                    {
                        // A line that fails at its first token isn't this line: the line's own recovery reads it.
                        if (_trying > 0 || (!block && failure.Index == from && (from == 0 || IsLayout(_tokens[from - 1]))))
                        {
                            throw failure;
                        }

                        var quiet = _quiet;
                        while (!IsEnd(Peek(0)) && _depth >= depth)
                        {
                            if (_depth == depth && (block ? At(0, "{{Dedent}}") : At(0, "{{Newline}}") || At(0, "{{Dedent}}") || At(0, "{{Indent}}")))
                            {
                                break;
                            }

                            Advance();
                        }

                        var start = from + CountTokens(failure);
                        for (var i = mark; i < into.Count; i++)
                        {
                            start += CountTokens(into[i]);
                        }

                        var node = Make(Kind.Error, Tokens(start), start);
                        into.Add(Unwound(failure, node) ?? node);
                        Report(failure, from, node, quiet);
                        _quiet = _pos;
                    }

                    /// <summary>
                    /// The productions <paramref name="failure"/> abandoned, rebuilt from what each had read,
                    /// with <paramref name="error"/> at the end of the innermost one that read anything.
                    /// Null when none had. Each one's span runs to where the parser is now.
                    /// </summary>
                    private Node? Unwound(Failure failure, Node error)
                    {
                        Node? node = null;
                        foreach (var frame in failure.Frames)
                        {
                            var children = new global::System.Collections.Generic.List<Element>(frame.Children);
                            if (node != null)
                            {
                                children.Add(node);
                            }
                            else if (children.Count > 0)
                            {
                                children.Add(error);
                            }
                            else
                            {
                                continue;
                            }

                            node = Make(frame.Kind, children, frame.From);
                        }

                        return node;
                    }

                    /// <summary>The tokens the productions <paramref name="failure"/> abandoned had read.</summary>
                    private static int CountTokens(Failure failure)
                    {
                        var count = 0;
                        foreach (var frame in failure.Frames)
                        {
                            foreach (var element in frame.Children)
                            {
                                count += CountTokens(element);
                            }
                        }

                        return count;
                    }

                    /// <summary>
                    /// A NEWLINE followed by a line that neither the list nor what follows it can start:
                    /// reports it and skips it.
                    /// </summary>
                    private void BadLine(global::System.Collections.Generic.List<Element> into, Position at, global::System.Action<global::System.Collections.Generic.List<string>> expected, Kind within)
                    {
                        into.Add(new Leaf(Advance(), "{{Newline}}"));
                        Recover(new Failure(_pos, at, Join(expected)), into, _pos, into.Count, _depth, within);
                    }

                    /// <summary>
                    /// Reports a failure, unless it is where the last recovery stopped, or the lexer has
                    /// already reported a token on its line.
                    /// </summary>
                    private void Report(Failure failure, int from, Node node, int quiet, Diagnostic? inner = null)
                    {
                        if (Diagnose(failure, from, node, quiet, inner) is { } diagnostic)
                        {
                            _diagnostics.Add(diagnostic);
                        }
                    }

                    private Diagnostic? Diagnose(Failure failure, int from, Node node, int quiet, Diagnostic? inner)
                    {
                        if (failure.Index == quiet)
                        {
                            return null;
                        }

                        for (var i = from; i < global::System.Math.Max(_pos, failure.Index + 1) && i < _tokens.Count; i++)
                        {
                            if (IsError(_tokens[i]))
                            {
                                return null;
                            }
                        }

                        var token = _tokens[failure.Index];
                        Span span;
                        string found;
                        if (Matches(token, "{{Indent}}") && failure.Expected != EndOfLine)
                        {
                            // The line ended before what was expected; the indented line after it isn't the mistake.
                            (span, found) = (new Span(EndOfPrevious(failure.Index), 0), EndOfLine);
                        }
                        else if (Matches(token, "{{Indent}}"))
                        {
                            // An indented line where none belongs is reported at its first token.
                            var first = _tokens[global::System.Math.Min(failure.Index + 1, _tokens.Count - 1)];
                            (span, found) = (first.Span, Describe(token));
                        }
                        else if (IsLayout(token))
                        {
                            (span, found) = (new Span(EndOfPrevious(failure.Index), 0), Describe(token));
                        }
                        else
                        {
                            (span, found) = (token.Span, Describe(token));
                        }

                        return new Diagnostic(span, $"Expected {failure.Expected}, found {found}", node, failure.Index, failure.At, failure.Expected, found, inner);
                    }

                    /// <summary>
                    /// Ends a line that read in full: anything after it is reported and skipped, with
                    /// the lines indented under it, and kept in an Error node at the end of the line's node.
                    /// </summary>
                    private void EndLine(global::System.Collections.Generic.List<Element> into, int from, int mark, int depth)
                    {
                        if (At(0, "{{Newline}}") || At(0, "{{Dedent}}") || IsEnd(Peek(0)))
                        {
                            return;
                        }

                        var failure = new Failure(_pos, null, EndOfLine);
                        if (_trying > 0)
                        {
                            throw failure;
                        }

                        var quiet = _quiet;
                        var start = _pos;
                        Skip(depth);
                        var node = Make(Kind.Error, Tokens(start), start);
                        if (into.Count == mark + 1 && into[mark] is Node line)
                        {
                            var children = new global::System.Collections.Generic.List<Element>(line.Children) { node };
                            into[mark] = new Node(line.Kind, children, Span.FromBounds(line.Span.Start, global::System.Math.Max(line.Span.End, node.Span.End)));
                        }
                        else
                        {
                            into.Add(node);
                        }

                        Report(failure, from, node, quiet);
                        _quiet = _pos;
                    }

                    /// <summary>What a syntax error says was expected: the labels <paramref name="fill"/> adds, each once, as "a, b or c".</summary>
                    private static string Join(global::System.Action<global::System.Collections.Generic.List<string>> fill) => Join(fill, after: false) ?? "";

                    /// <param name="after">
                    /// Whether the labels are what may come after a line: at the end of a block, the end
                    /// of a line or of the input isn't what is missing, and null means nothing else is.
                    /// </param>
                    private static string? Join(global::System.Action<global::System.Collections.Generic.List<string>> fill, bool after)
                    {
                        var labels = new global::System.Collections.Generic.List<string>();
                        fill(labels);
                        var distinct = new global::System.Collections.Generic.List<string>();
                        foreach (var label in labels)
                        {
                            if (!distinct.Contains(label) && !(after && (label == EndOfLine || label == TokenLabel("{{GrammarAnalysis.EndOfFile}}"))))
                            {
                                distinct.Add(label);
                            }
                        }

                        return distinct.Count switch
                        {
                            0 => null,
                            1 => distinct[0],
                            _ => string.Join(", ", distinct.GetRange(0, distinct.Count - 1)) + " or " + distinct[distinct.Count - 1],
                        };
                    }

                    /// <summary>What a syntax error calls <paramref name="terminal"/> at <paramref name="at"/>.</summary>
                    private static string Label(Position at, string terminal) => ExpectedLabel(at) ?? TokenLabel(terminal);

                    /// <summary>
                    /// As a failure passes out of a production: keeps what the production had read, and
                    /// words a failure at its start as the production, then as the place it stands, where
                    /// the grammar has words for them. It never catches the failure.
                    /// </summary>
                    private static bool Unwind(Failure failure, int from, Kind kind, Position? at, global::System.Collections.Generic.List<Element> children)
                    {
                        failure.Frames.Add(new Frame(kind, new global::System.Collections.Generic.List<Element>(children), from));
                        if (failure.Index == from)
                        {
                            if (ExpectedLabel(kind) is { } production)
                            {
                                failure.Expected = production;
                            }

                            if (at is { } place && ExpectedLabel(place) is { } label)
                            {
                                failure.Expected = label;
                            }
                        }

                        return false;
                    }

                """);
            _indent++;
            TokenLabels();
            foreach (var production in _productions)
            {
                Production(production);
            }

            MisplacedLines();

            // Run words a line that can't start the input as what starts it.
            _expected.Add(_start);
            ExpectedMethods();
            _indent--;
            Line("}");
        }

        /// <summary>What a syntax error calls each named terminal, as the grammar words its kind.</summary>
        private void TokenLabels()
        {
            Line("/// <summary>What a syntax error calls a token: a literal as quoted, a named terminal as the grammar words its kind.</summary>");
            Line("private static string TokenLabel(string terminal)");
            Open();
            Line("switch (terminal)");
            Open();
            foreach (var pair in _kinds.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var fallback = pair.Key switch
                {
                    Newline or Dedent => EndOfLine,
                    Indent => "an indented line",
                    _ => pair.Key,
                };
                Line($"case {Quote(pair.Key)}: return ExpectedLabel(TokenKind.{pair.Value}) ?? {Quote(fallback)};");
            }

            Line($"case {Quote(GrammarAnalysis.EndOfFile)}: return ExpectedLabel(TokenKind.EndOfFile) ?? \"the end of the file\";");
            Line("default: return terminal;");
            Close();
            Close();
            Line();
        }

        /// <summary>An <c>Expected_</c> method for each production a syntax error names: what it says was expected where the production starts.</summary>
        private void ExpectedMethods()
        {
            var written = new HashSet<string>(StringComparer.Ordinal);
            while (_productions.FirstOrDefault(p => _expected.Contains(p) && !written.Contains(p)) is { } production)
            {
                written.Add(production);
                Line();
                Line($"/// <summary>What a syntax error says was expected where {production} starts, at <paramref name=\"at\"/>.</summary>");
                Line($"private static void Expected_{production}(global::System.Collections.Generic.List<string> labels, Position? at)");
                Open();
                Line("if (at is { } place && ExpectedLabel(place) is { } label)");
                Open();
                Line("labels.Add(label);");
                Close();
                Line($"else if (ExpectedLabel(Kind.{production}) is {{ }} production)");
                Open();
                Line("labels.Add(production);");
                Close();
                Line("else");
                Open();
                EmitWants(Expected(_file.Productions[production]));
                Close();
                Close();
            }
        }

        /// <summary>What a syntax error says was expected, as the code that adds it to a list of labels.</summary>
        private abstract record Want;

        /// <summary>A token that may come next: <c>TokenLabel</c>.</summary>
        private sealed record TokenWant(string Symbol) : Want;

        /// <summary>A literal or named terminal at a place in the grammar.</summary>
        private sealed record ItemWant(string Position, string Symbol) : Want;

        /// <summary>A production, at a place in the grammar or none.</summary>
        private sealed record ProductionWant(string? Position, string Production) : Want;

        /// <summary>A choice at a place in the grammar: its own words, or its options'.</summary>
        private sealed record GroupWant(string Position, ImmutableArray<Want> Options) : Want;

        /// <summary>Tokens, in the ordinal order of their labels.</summary>
        private sealed record SortedWant(ImmutableArray<string> Symbols) : Want;

        private void EmitWants(IEnumerable<Want> wants)
        {
            foreach (var want in wants)
            {
                switch (want)
                {
                    case TokenWant t:
                        Line($"labels.Add(TokenLabel({Quote(t.Symbol)}));");
                        break;
                    case ItemWant i:
                        Line($"labels.Add(Label(Position.{i.Position}, {Quote(i.Symbol)}));");
                        break;
                    case ProductionWant p:
                        _expected.Add(p.Production);
                        Line($"Expected_{p.Production}(labels, {(p.Position != null ? "Position." + p.Position : "null")});");
                        break;
                    case GroupWant g:
                    {
                        var n = ++_fresh;
                        Line($"if (ExpectedLabel(Position.{g.Position}) is {{ }} label{n})");
                        Open();
                        Line($"labels.Add(label{n});");
                        Close();
                        Line("else");
                        Open();
                        EmitWants(g.Options);
                        Close();
                        break;
                    }

                    case SortedWant s:
                        Open();
                        Line("var sorted = new global::System.Collections.Generic.List<string>();");
                        foreach (var symbol in s.Symbols)
                        {
                            Line($"sorted.Add(TokenLabel({Quote(symbol)}));");
                        }

                        Line("sorted.Sort(string.CompareOrdinal);");
                        Line("labels.AddRange(sorted);");
                        Close();
                        break;
                }
            }
        }

        /// <summary>
        /// Writes <paramref name="prefix"/>, a lambda that adds <paramref name="wants"/> to a list
        /// of labels, and <paramref name="suffix"/>.
        /// </summary>
        private void WantsLambda(string prefix, IEnumerable<Want> wants, string suffix)
        {
            Line(prefix + "static labels =>");
            Open();
            EmitWants(wants);
            _indent--;
            Line("}" + suffix);
        }

        /// <summary>The place <paramref name="node"/> stands in the grammar, as code: <c>Position.X</c>, or null.</summary>
        private string PositionOf(GrammarNode node) => _positions.NameOf(node) is { } name ? "Position." + name : "null";

        private string Place(GrammarNode node) => _positions.NameOf(node) ?? throw new InvalidOperationException($"no position for {GrammarAnalysis.Render(node)}");

        /// <summary>
        /// Tries a failed line as each production that stands on a line of its own somewhere in
        /// the grammar, the ones another starts with first.
        /// </summary>
        private void MisplacedLines()
        {
            var leading = _lineProductions.ToDictionary(p => p, p => Leading(p), StringComparer.Ordinal);
            var order = _lineProductions
                .OrderBy(p => leading[p].Count(q => q != p && _lineProductions.Contains(q)))
                .ThenBy(p => p, StringComparer.Ordinal)
                .ToList();
            Lines("""
                /// <summary>How deep misplaced-line attempts are nested.</summary>
                private int _trying;

                /// <summary>The failure of the misplaced-line attempt that read furthest.</summary>
                private Failure? _attempt;

                /// <summary>
                /// Reads the line at <paramref name="from"/> as another line of the grammar: the node
                /// for it, or null when it reads as none, with the position where it was.
                /// </summary>
                private Node? Misplaced(int from, int depth)
                {
                    if (_trying > 0)
                    {
                        return null;
                    }

                    var pos = _pos;
                    var d = _depth;
                    _trying++;
                    try
                    {
                """);
            _indent += 2;
            foreach (var (production, i) in order.Select((p, i) => (p, i)))
            {
                var first = _analysis.FirstOf(new[] { production }).Select(GrammarAnalysis.Split).Where(x => x.Length > 0).ToList();
                Line("_pos = from;");
                Line("_depth = depth;");
                Line($"if (({Predict(first, new List<ImmutableArray<string>>(), 0)}) && TryLine(from, depth, children => Parse_{production}(children, null)) is {{ }} line{i})");
                Open();
                Line($"return line{i};");
                Close();
            }

            _indent -= 2;
            Lines($$"""
                    }
                    finally
                    {
                        _trying--;
                    }

                    _pos = pos;
                    _depth = d;
                    return null;
                }

                private Node? TryLine(int from, int depth, global::System.Action<global::System.Collections.Generic.List<Element>> parse)
                {
                    var children = new global::System.Collections.Generic.List<Element>();
                    try
                    {
                        parse(children);
                        ExpectEndOfLine();
                        return Make(Kind.Misplaced, children, from);
                    }
                    catch (Failure failure)
                    {
                        // The attempt that read furthest; of two that read as far, the later, which starts with the other.
                        if (_attempt == null || failure.Index >= _attempt.Index)
                        {
                            _attempt = failure;
                        }

                        _pos = from;
                        _depth = depth;
                        return null;
                    }
                }
                """);
        }

        /// <summary>The productions <paramref name="production"/> can start with, itself included.</summary>
        private HashSet<string> Leading(string production)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            var todo = new Stack<string>(new[] { production });
            while (todo.Count > 0)
            {
                var name = todo.Pop();
                if (IsTerminal(name) || !result.Add(name))
                {
                    continue;
                }

                foreach (var next in LeadingNames(_file.Productions[name]))
                {
                    todo.Push(next);
                }
            }

            return result;
        }

        private IEnumerable<string> LeadingNames(GrammarNode node)
        {
            switch (node)
            {
                case Reference r:
                    return new[] { r.Name };
                case Sequence s:
                {
                    var result = new List<string>();
                    foreach (var item in s.Items)
                    {
                        result.AddRange(LeadingNames(item));
                        if (!IsNullable(item))
                        {
                            break;
                        }
                    }

                    return result;
                }

                case Alternatives a:
                    return a.Options.SelectMany(LeadingNames).ToList();
                case Optional o:
                    return LeadingNames(o.Item);
                case Repeat r:
                    return LeadingNames(r.Item);
                default:
                    return Array.Empty<string>();
            }
        }

        /// <summary>What can come right before and right after a part of a production, one token each.</summary>
        /// <param name="After">What a syntax error says is expected after the part.</param>
        /// <param name="Rule">The BNF rule the part is in.</param>
        /// <param name="Tail">The symbols after the part in that rule.</param>
        /// <param name="AtStart">Whether nothing of the production can be read before this.</param>
        private sealed record Context(
            string Production,
            HashSet<string> Precede,
            HashSet<string> Follow,
            IReadOnlyList<Want> After,
            string Rule,
            ImmutableArray<string> Tail,
            bool AtStart);

        private void Production(string production)
        {
            var body = _file.Productions[production];
            Line($"// {production} ::= {GrammarAnalysis.Render(body)}");
            Line($"private void Parse_{production}(global::System.Collections.Generic.List<Element> into, Position? at)");
            Open();
            Line("var from = _pos;");
            Line("var children = new global::System.Collections.Generic.List<Element>();");
            var follow = FirstTokens(_analysis.FollowOf(Array.Empty<string>(), production));
            var context = new Context(
                production,
                new HashSet<string>(_analysis.PrecedeOf(production), StringComparer.Ordinal),
                follow,
                follow.OrderBy(t => t, StringComparer.Ordinal).Select(t => (Want)new TokenWant(t)).ToList(),
                production,
                ImmutableArray<string>.Empty,
                AtStart: true);
            Line("try");
            Open();
            Code(body, context, top: true);
            Close();
            Line($"catch (Failure failure) when (Unwind(failure, from, Kind.{production}, at, children))");
            Open();
            Line("throw;");
            Close();
            Line();
            Line($"into.Add(Make(Kind.{production}, children, from));");
            Close();
            Line();
        }

        /// <summary>The code that reads <paramref name="node"/> into <c>children</c>.</summary>
        private void Code(GrammarNode node, Context context, bool top = false)
        {
            var line = !top
                && (node.Value is Alternatives || (node.Value is Reference r && !IsTerminal(r.Name)))
                && IsLine(context.Precede, LineStarts)
                && IsLine(context.Follow, LineEnds);
            if (!line)
            {
                Read(node, context, top);
                return;
            }

            // A line: recover from a failure in it by skipping to its end. A misplaced line may
            // stand before the line that belongs here: then try that on the next line, unless
            // the next line starts what follows.
            if (node.Value is Reference reference)
            {
                _lineProductions.Add(reference.Name);
                if (!_lineTargets.TryGetValue(context.Production, out var targets))
                {
                    _lineTargets[context.Production] = targets = new List<string>();
                }

                if (!targets.Contains(reference.Name))
                {
                    targets.Add(reference.Name);
                }

                if (context.AtStart)
                {
                    _startsWithLine.Add(context.Production);
                }
            }

            var follows = Matching(_analysis.FollowOf(context.Tail, context.Rule)
                .Select(GrammarAnalysis.Split)
                .Where(x => x.Length > 0 && x[0] == Newline)
                .ToList(), 0);
            var n = ++_fresh;
            Line("{");
            _indent++;
            Line($"var from{n} = _pos;");
            Line($"var mark{n} = children.Count;");
            Line($"var depth{n} = _depth;");
            Line("while (true)");
            Open();
            Line("try");
            Open();
            Read(node, context, top);
            Close();
            Line("catch (Failure failure)");
            Open();
            // The line is still to be read after a misplaced one: the next line at its indentation
            // may be it, unless that line starts what follows. After a line that didn't read, the
            // lines that follow read the next line, if any lines follow.
            Line(follows == "false"
                ? $"Recover(failure, children, from{n}, mark{n}, depth{n}, Kind.{context.Production});"
                : $"var misplaced{n} = Recover(failure, children, from{n}, mark{n}, depth{n}, Kind.{context.Production});");
            Line(follows == "false"
                ? $"if (!At(0, {Quote(Newline)}) || _depth != depth{n})"
                : $"if (!misplaced{n} || !At(0, {Quote(Newline)}) || _depth != depth{n} || {follows})");
            Open();
            Line("break;");
            Close();
            Line($"children.Add(new Leaf(Advance(), {Quote(Newline)}));");
            Line($"from{n} = _pos;");
            Line($"mark{n} = children.Count;");
            Line("continue;");
            Close();
            Line($"EndLine(children, from{n}, mark{n}, depth{n});");
            Line("break;");
            Close();
            _indent--;
            Line("}");
        }

        /// <summary>A test that the input starts with one of <paramref name="sequences"/>.</summary>
        private static string Matching(List<ImmutableArray<string>> sequences, int depth)
        {
            var tests = new List<string>();
            foreach (var group in sequences.Where(x => x.Length > depth).GroupBy(x => x[depth], StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var test = $"At({depth}, {Quote(group.Key)})";
                tests.Add(group.Any(x => x.Length == depth + 1) ? test : $"({test} && ({Matching(group.ToList(), depth + 1)}))");
            }

            return tests.Count == 0 ? "false" : string.Join(" || ", tests);
        }

        private void Read(GrammarNode node, Context context, bool top)
        {
            switch (node)
            {
                case Literal l:
                    Line($"Expect(children, {Quote(Symbol(l))}, Position.{Place(node)});");
                    break;

                case Reference { Name: Newline } r:
                {
                    // At the end of a block, what was missing is what comes after the NEWLINE.
                    var after = context.After.Where(w => w is not TokenWant { Symbol: Newline or Dedent or GrammarAnalysis.EndOfFile }).ToList();
                    if (after.Count > 0)
                    {
                        WantsLambda($"Expect(children, {Quote(r.Name)}, Position.{Place(node)}, ", after, ");");
                    }
                    else
                    {
                        Line($"Expect(children, {Quote(r.Name)}, Position.{Place(node)});");
                    }

                    break;
                }

                case Reference r when IsTerminal(r.Name):
                    Line($"Expect(children, {Quote(r.Name)}, Position.{Place(node)});");
                    break;

                case Reference r:
                    Line($"Parse_{r.Name}(children, Position.{Place(node)});");
                    break;

                case Sequence s:
                {
                    var items = s.Items;
                    var contexts = Enumerable.Range(0, items.Length).Select(i => ItemContext(s, i, context)).ToList();
                    var i = 0;
                    var header = HeaderEnd(s);
                    if (header > 0)
                    {
                        Header(s, header, contexts);
                        i = header;
                    }

                    while (i < items.Length)
                    {
                        var dedent = IsToken(items[i], Indent) ? Enumerable.Range(i + 1, items.Length - i - 1).FirstOrDefault(m => IsToken(items[m], Dedent)) : 0;
                        Code(items[i], contexts[i]);
                        if (dedent > i + 1)
                        {
                            Block(s, i + 1, dedent, contexts);
                            i = dedent;
                        }
                        else
                        {
                            i++;
                        }
                    }

                    break;
                }

                case Alternatives a:
                {
                    var rule = _analysis.RuleOf(node);
                    var nullable = a.Options.FirstOrDefault(o => IsNullable(o));
                    var keyword = "if";
                    for (var i = 0; i < a.Options.Length; i++)
                    {
                        if (a.Options[i].Value == nullable.Value && nullable.Value != null)
                        {
                            continue;
                        }

                        Line($"{keyword} ({Predict(rule, i)})");
                        Open();
                        Code(a.Options[i], context with { Rule = rule, Tail = ImmutableArray<string>.Empty });
                        Close();
                        keyword = "else if";
                    }

                    Line("else");
                    Open();
                    if (nullable.Value != null)
                    {
                        Code(nullable, context with { Rule = rule, Tail = ImmutableArray<string>.Empty });
                    }
                    else
                    {
                        // An option that is one token reads it when the token after it fits no
                        // option: the line goes wrong after that token, and says so there.
                        var single = a.Options
                            .Select((o, i) => (Option: o, Token: SingleToken(o), Index: i))
                            .Where(x => x.Token != null && Predict(rule, x.Index) != $"At(0, {Quote(x.Token)})")
                            .GroupBy(x => x.Token!, StringComparer.Ordinal)
                            .Select(g => (g.First().Option, g.First().Token))
                            .ToList();
                        foreach (var (option, token) in single)
                        {
                            Line($"if (At(0, {Quote(token!)}))");
                            Open();
                            Code(option, context with { Rule = rule, Tail = ImmutableArray<string>.Empty });
                            Close();
                            Line("else");
                            Open();
                        }

                        // A token on the line that no option starts with: when one option is a line
                        // and a block under it, its line is wrong and its block is still read.
                        var headed = a.Options.Where(o => o.Value is Sequence s && HeaderEnd(s) > 0 && !IsNullable(o)).ToList();
                        if (headed.Count == 1)
                        {
                            Line($"if (!(At(0, {Quote(Newline)}) || At(0, {Quote(Indent)}) || At(0, {Quote(Dedent)}) || IsEnd(Peek(0))))");
                            Open();
                            Code(headed[0], context with { Rule = rule, Tail = ImmutableArray<string>.Empty });
                            Close();
                            Line("else");
                            Open();
                        }

                        // When options share a first token and it is here, the mistake is the token after it.
                        foreach (var (token, next) in SecondTokens(a).Where(x => single.All(y => y.Token != x.Token)))
                        {
                            Line($"if (At(0, {Quote(token)}))");
                            Open();
                            WantsLambda($"throw new Failure(_pos + 1, Position.{Place(node)}, Join(", next, "));");
                            Close();
                        }

                        WantsLambda(
                            $"throw new Failure(_pos, Position.{Place(node)}, ExpectedLabel(Position.{Place(node)}) ?? Join(",
                            a.Options.SelectMany(o => Expected(o)),
                            "));");
                        if (headed.Count == 1)
                        {
                            Close();
                        }

                        foreach (var _ in single)
                        {
                            Close();
                        }
                    }

                    Close();
                    break;
                }

                case Optional o:
                    Line($"if ({Predict(_analysis.RuleOf(node), 0)})");
                    Open();
                    Code(o.Item, context with { Rule = _analysis.RuleOf(node), Tail = ImmutableArray<string>.Empty });
                    Close();
                    break;

                case Repeat r:
                {
                    var rule = _analysis.RuleOf(node);
                    var (last, _) = _analysis.LastOf(Symbols(r.Item));
                    var follow = FirstTokens(_analysis.FirstOf(Symbols(r.Item)));
                    follow.Remove("");
                    var item = context with
                    {
                        Precede = new HashSet<string>(context.Precede.Concat(last), StringComparer.Ordinal),
                        Follow = new HashSet<string>(context.Follow.Concat(follow), StringComparer.Ordinal),
                        After = Expected(r.Item).Concat(context.After).ToList(),
                        Rule = rule,
                        Tail = ImmutableArray.Create(rule),
                    };
                    if (r.AtLeastOnce)
                    {
                        Code(r.Item, item with { Rule = context.Rule, Tail = context.Tail.Insert(0, rule) });
                    }

                    var n = ++_fresh;
                    Line("while (true)");
                    Open();
                    Line($"var before{n} = _pos;");
                    Line($"if ({Predict(rule, 0)})");
                    Open();
                    Code(r.Item, item);
                    Close();

                    // A list of lines, NEWLINE X: a line that no X starts, and that doesn't start
                    // what follows the list, is a bad line of the list.
                    if (r.Item.Value is Sequence { Items.Length: 2 } lines
                        && lines.Items[0].Value is Reference { Name: Newline })
                    {
                        var next = _analysis.Lookahead(rule, 1)
                            .Select(GrammarAnalysis.Split)
                            .Where(s => s.Length == 2 && s[0] == Newline)
                            .Select(s => s[1])
                            .Distinct(StringComparer.Ordinal)
                            .ToImmutableArray();
                        var expected = Expected(lines.Items[1]).Concat(next.Length > 0 ? new Want[] { new SortedWant(next) } : Array.Empty<Want>());
                        Line($"else if (At(0, {Quote(Newline)}) && !({Predict(rule, 1)}))");
                        Open();
                        WantsLambda($"BadLine(children, Position.{Place(lines.Items[1])}, ", expected, $", Kind.{context.Production});");
                        Close();
                    }

                    Line("else");
                    Open();
                    Line("break;");
                    Close();
                    Line($"if (_pos == before{n})");
                    Open();
                    Line("break;");
                    Close();
                    Close();
                    break;
                }

                case CharacterClass c:
                    throw new GrammarException($"character class {c.Text} in a syntactic production");
            }
        }

        /// <summary>What comes before and after item <paramref name="i"/> of <paramref name="sequence"/>.</summary>
        private Context ItemContext(Sequence sequence, int i, Context context)
        {
            var before = sequence.Items.Take(i).SelectMany(x => Symbols(x)).ToList();
            var after = sequence.Items.Skip(i + 1).SelectMany(x => Symbols(x)).ToImmutableArray();
            var (last, nullableBefore) = _analysis.LastOf(before);
            if (nullableBefore)
            {
                last.UnionWith(context.Precede);
            }

            var follow = FirstTokens(_analysis.FirstOf(after));
            var labels = ExpectedItems(sequence.Items.Skip(i + 1));
            if (follow.Remove(""))
            {
                follow.UnionWith(context.Follow);
                labels.AddRange(context.After);
            }

            return context with { Precede = last, Follow = follow, After = labels, Tail = after.AddRange(context.Tail), AtStart = context.AtStart && nullableBefore };
        }

        private bool IsToken(GrammarNode node, string terminal) => node.Value is Reference r && r.Name == terminal && IsTerminal(terminal);

        /// <summary>
        /// Where the first part of a line ends: at the first item after the first that can start
        /// with INDENT, the block indented under the line. 0 when there is none.
        /// </summary>
        private int HeaderEnd(Sequence sequence)
        {
            for (var j = 1; j < sequence.Items.Length; j++)
            {
                if (FirstTokens(_analysis.FirstOf(Symbols(sequence.Items[j]))).Contains(Indent))
                {
                    return j;
                }
            }

            return 0;
        }

        /// <summary>
        /// The first part of a line, up to the block under it: a failure in it skips to the
        /// block, which is still read.
        /// </summary>
        private void Header(Sequence sequence, int end, List<Context> contexts)
        {
            var n = ++_fresh;
            Line("{");
            _indent++;
            Line($"var from{n} = _pos;");
            Line($"var mark{n} = children.Count;");
            Line($"var depth{n} = _depth;");
            Line("try");
            Open();
            for (var i = 0; i < end; i++)
            {
                Code(sequence.Items[i], contexts[i]);
            }

            // When only the block or the end of the line can come next, anything else ends the part.
            var next = contexts[end - 1].Follow;
            if (next.All(t => t == Indent || LineEnds.Contains(t)))
            {
                var item = sequence.Items[end];
                var expected = item.Value is Reference r && !IsTerminal(r.Name) ? $"ExpectedLabel(Position.{Place(item)}) ?? EndOfLine" : "EndOfLine";
                Line($"if (!(At(0, {Quote(Indent)}) || At(0, {Quote(Newline)}) || At(0, {Quote(Dedent)}) || IsEnd(Peek(0))))");
                Open();
                Line($"throw new Failure(_pos, {PositionOf(item)}, {expected});");
                Close();
            }

            Close();
            Line("catch (Failure failure)");
            Open();
            Line($"RecoverPart(failure, children, from{n}, mark{n}, depth{n}, block: false);");
            Close();
            _indent--;
            Line("}");
        }

        /// <summary>The lines of an indented block: a failure no line recovered from skips to the block's end.</summary>
        private void Block(Sequence sequence, int start, int end, List<Context> contexts)
        {
            var n = ++_fresh;
            Line("{");
            _indent++;
            Line($"var from{n} = _pos;");
            Line($"var mark{n} = children.Count;");
            Line($"var depth{n} = _depth;");
            Line("try");
            Open();
            for (var i = start; i < end; i++)
            {
                Code(sequence.Items[i], contexts[i]);
            }

            Close();
            Line("catch (Failure failure)");
            Open();
            Line($"RecoverPart(failure, children, from{n}, mark{n}, depth{n}, block: true);");
            Close();
            _indent--;
            Line("}");
        }

        // ------------------------------------------------------------ lookahead

        /// <summary>
        /// The test for option <paramref name="option"/> of <paramref name="rule"/>: its first
        /// token, then each next token for as long as another option can start the same way.
        /// </summary>
        private string Predict(string rule, int option)
        {
            var count = _analysis.RuleNamed(rule).Options.Length;
            var mine = _analysis.Lookahead(rule, option).Select(GrammarAnalysis.Split).Where(s => s.Length > 0).ToList();
            var others = Enumerable.Range(0, count).Where(j => j != option)
                .SelectMany(j => _analysis.Lookahead(rule, j))
                .Select(GrammarAnalysis.Split)
                .Where(s => s.Length > 0)
                .ToList();
            return Predict(mine, others, 0);
        }

        /// <summary>
        /// Tests token <paramref name="depth"/> of the sequences that <paramref name="mine"/> and
        /// <paramref name="others"/> have read the same up to it.
        /// </summary>
        private static string Predict(List<ImmutableArray<string>> mine, List<ImmutableArray<string>> others, int depth)
        {
            var tests = new List<string>();
            foreach (var group in mine.Where(s => s.Length > depth).GroupBy(s => s[depth], StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var test = $"At({depth}, {Quote(group.Key)})";
                var rivals = others.Where(s => s.Length > depth && s[depth] == group.Key).ToList();
                if (rivals.Count == 0 || group.Any(s => s.Length == depth + 1))
                {
                    // No other option starts this way, or this sequence ends here: the
                    // analysis found no conflict, so no other one does.
                    tests.Add(test);
                }
                else
                {
                    tests.Add($"({test} && ({Predict(group.ToList(), rivals, depth + 1)}))");
                }
            }

            return tests.Count == 0 ? "false" : string.Join(" || ", tests);
        }

        /// <summary>
        /// What a syntax error says was expected where <paramref name="node"/> starts. The grammar's
        /// <c>ExpectedLabel</c> words each place, production and kind of token, so the parser
        /// puts the words together when it reports the error.
        /// </summary>
        private IEnumerable<Want> Expected(GrammarNode node)
        {
            switch (node)
            {
                case Literal l:
                    return new[] { new ItemWant(Place(node), Symbol(l)) };
                case Reference r when IsTerminal(r.Name):
                    return new[] { new ItemWant(Place(node), r.Name) };
                case Reference r:
                    return new[] { new ProductionWant(Place(node), r.Name) };
                case Sequence s:
                    return ExpectedItems(s.Items);
                case Alternatives a:
                    return new[] { new GroupWant(Place(node), a.Options.SelectMany(o => Expected(o)).ToImmutableArray()) };
                case Optional o:
                    return Expected(o.Item);
                case Repeat r:
                    return Expected(r.Item);
                default:
                    return Array.Empty<Want>();
            }
        }

        private List<Want> ExpectedItems(IEnumerable<GrammarNode> items)
        {
            var result = new List<Want>();
            foreach (var item in items)
            {
                result.AddRange(Expected(item));
                if (!IsNullable(item))
                {
                    break;
                }
            }

            return result;
        }

        /// <summary>The token an option is, when it is one token and nothing else.</summary>
        private string? SingleToken(GrammarNode option) => option.Value switch
        {
            Literal l => Symbol(l),
            Reference r when IsTerminal(r.Name) && r.Name != Newline => r.Name,
            Sequence { Items.Length: 1 } s => SingleToken(s.Items[0]),
            _ => null,
        };

        /// <summary>
        /// For each first token that two or more options start with as a token of their own:
        /// what the options expect after it.
        /// </summary>
        private IEnumerable<(string Token, List<Want> Next)> SecondTokens(Alternatives choice)
        {
            var leads = choice.Options
                .Select(o => (Option: o, Items: o.Value is Sequence s ? s.Items : ImmutableArray.Create(o)))
                .Select(x => (x.Items, Token: x.Items[0].Value switch
                {
                    Literal l => Symbol(l),
                    Reference r when IsTerminal(r.Name) => r.Name,
                    _ => null,
                }, First: FirstTokens(_analysis.FirstOf(Symbols(x.Option)))))
                .ToList();
            foreach (var group in leads.Where(x => x.Token != null).GroupBy(x => x.Token!, StringComparer.Ordinal))
            {
                if (group.Count() < 2 || leads.Any(x => x.Token != group.Key && x.First.Contains(group.Key)))
                {
                    continue;
                }

                yield return (group.Key, group.SelectMany(x => ExpectedItems(x.Items.Skip(1))).ToList());
            }
        }

        private bool IsTerminal(string name) => _terminals.Contains(name);

        private static string Symbol(Literal literal) => $"'{literal.Text}'";

        private ImmutableArray<string> Symbols(GrammarNode node) => _analysis.SymbolsOf(node);

        private bool IsNullable(GrammarNode node) => node.Value != null && _analysis.LastOf(Symbols(node)).Nullable;

        private static bool IsLine(HashSet<string> tokens, HashSet<string> layout) => tokens.Count > 0 && tokens.All(layout.Contains);

        private static HashSet<string> FirstTokens(IEnumerable<string> sequences) =>
            new HashSet<string>(sequences.Select(s => GrammarAnalysis.Split(s).FirstOrDefault() ?? ""), StringComparer.Ordinal);

        // ------------------------------------------------------------ writing

        private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

        private void Open()
        {
            Line("{");
            _indent++;
        }

        private void Close()
        {
            _indent--;
            Line("}");
        }

        private void Line(string text = "")
        {
            if (text.Length > 0)
            {
                _out.Append(' ', _indent * 4);
            }

            _out.Append(text).Append('\n');
        }

        private void Lines(string text)
        {
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                Line(line);
            }
        }
    }
}
