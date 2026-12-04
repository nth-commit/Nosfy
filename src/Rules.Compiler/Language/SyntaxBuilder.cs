using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;
using Element = Rules.Compiler.Language.RulesGrammar.Element;
using Kind = Rules.Compiler.Language.RulesGrammar.Kind;
using Leaf = Rules.Compiler.Language.RulesGrammar.Leaf;
using Node = Rules.Compiler.Language.RulesGrammar.Node;

namespace Rules.Compiler.Language
{
    /// <summary>
    /// Turns the tree <see cref="RulesGrammar"/> reads into the syntax records, and makes the
    /// checks the grammar can't express: a rule ID's form, the order of a rule's lines, a
    /// rule or case without an effect, a dotted name where a pattern needs one.
    /// </summary>
    /// <remarks>
    /// The generated parser reads a line that stands in the wrong place as the line it is
    /// (a Misplaced node), and a line it can't read as an Error node. The lines of a rule
    /// or case are read here in the order they stand, and a misplaced line gets a message
    /// that says where it belongs in place of the parser's.
    /// </remarks>
    internal sealed class SyntaxBuilder
    {
        private static readonly Regex RuleIdPattern = new Regex("^[A-Z][A-Z0-9]*[0-9]$");

        /// <summary>C# type keywords. As a condition, one of these names a type, never a selector.</summary>
        private static readonly HashSet<string> CSharpTypes = new HashSet<string>
        {
            "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "nint",
            "nuint", "long", "ulong", "short", "ushort", "object", "string", "void",
        };

        private readonly IReadOnlyList<Token> _tokens;
        private readonly Node _root;
        private readonly List<RulesDiagnostic> _output;

        /// <summary>The parser's errors and the builder's, in the order they were made.</summary>
        private readonly List<Entry> _entries = new List<Entry>();

        private readonly Dictionary<Node, Entry> _byNode = new Dictionary<Node, Entry>();

        /// <summary>Error nodes the builder reports in its own words, so they don't count as failed lines.</summary>
        private readonly HashSet<Node> _structural = new HashSet<Node>();

        /// <summary>Misplaced lines the builder took as lines in their place.</summary>
        private readonly HashSet<Node> _accepted = new HashSet<Node>();

        /// <summary>Errors the builder has reported; a rule or case that adds one has failed.</summary>
        private int _reports;

        public SyntaxBuilder(IReadOnlyList<Token> tokens, RulesGrammar.Result result, List<RulesDiagnostic> output)
        {
            _tokens = tokens;
            _root = result.Root;
            _output = output;
            foreach (var error in result.Diagnostics)
            {
                var entry = new Entry(error.Span.Start, Syntax(error.Span, error.Message)) { Error = error };
                _entries.Add(entry);
                _byNode[error.Node] = entry;
            }
        }

        private sealed class Entry
        {
            public Entry(int start, RulesDiagnostic? diagnostic)
            {
                Start = start;
                Diagnostic = diagnostic;
            }

            public int Start { get; }

            public RulesDiagnostic? Diagnostic { get; set; }

            public RulesGrammar.Diagnostic? Error { get; set; }
        }

        public RuleSetSyntax Build()
        {
            var start = _tokens[0].Span.Start;
            QualifiedNameSyntax? name = null;
            Token? version = null;
            var usings = ImmutableArray.CreateBuilder<UsingSyntax>();
            var items = ImmutableArray.CreateBuilder<ItemSyntax>();
            var first = true;
            foreach (var child in FileLines(_root))
            {
                var (node, misplaced) = Unwrap(child);
                if (first && _root.Kind == Kind.File)
                {
                    first = false;
                    if (node.Kind == Kind.Header && misplaced == null)
                    {
                        (name, version) = Header(node);
                        continue;
                    }

                    if (FirstLeaf(child) is { } leaf && (leaf.Token.IsKeyword("namespace") || leaf.Token.IsKeyword("version")))
                    {
                        (name, version) = BrokenHeader(child);
                        continue;
                    }
                }

                switch (node.Kind)
                {
                    case Kind.Header:
                        // Only the first line can be a header.
                        var keyword = FirstToken(node);
                        var message = $"Expected 'rule', 'selector', 'prelude' or 'target', found '{keyword.Text}'";
                        if (misplaced != null)
                        {
                            Replace(misplaced, keyword.Span, message);
                        }
                        else
                        {
                            Report(keyword.Span, message);
                        }

                        break;
                    case Kind.Using:
                        usings.Add(Using(node));
                        if (misplaced != null && items.Count > 0)
                        {
                            Replace(misplaced, FirstToken(node).Span, "'using' directives must come before other items");
                        }

                        break;
                    case Kind.Item or Kind.Selector or Kind.Prelude or Kind.Target or Kind.Rule or Kind.Error:
                        if (Item(node) is { } item)
                        {
                            items.Add(item);
                        }

                        break;
                }
            }

            var ruleSet = new RuleSetSyntax(name, version, usings.ToImmutable(), items.ToImmutable(), TextSpan.FromBounds(start, Math.Max(start, _root.Span.End)));
            CheckDottedNames();
            _output.AddRange(_entries.Where(e => e.Diagnostic != null).OrderBy(e => e.Start).Select(e => e.Diagnostic!));
            return ruleSet;
        }

        // ------------------------------------------------------------ diagnostics

        private static RulesDiagnostic Syntax(TextSpan span, string message) =>
            new RulesDiagnostic(RulesDiagnostics.SyntaxError, span, message);

        /// <summary>An error of the builder's own.</summary>
        private void Report(TextSpan span, string message)
        {
            _reports++;
            _entries.Add(new Entry(span.Start, Syntax(span, message)));
        }

        /// <summary>Puts a message of the builder's in place of the parser's error for <paramref name="node"/>, or reports it.</summary>
        private void Replace(Node node, TextSpan span, string message)
        {
            Drop(node);
            Report(span, message);
        }

        /// <summary>Drops the parser's error for a misplaced line, which the builder reports in its own words if at all.</summary>
        private void DropMisplaced(Node? misplaced)
        {
            if (misplaced != null)
            {
                Drop(misplaced);
            }
        }

        /// <summary>Drops the parser's error for <paramref name="node"/>.</summary>
        private void Drop(Node node)
        {
            if (_byNode.TryGetValue(node, out var entry))
            {
                entry.Diagnostic = null;
            }
        }

        /// <summary>Says what the parser's error for <paramref name="node"/> expected in other words, keeping what it found.</summary>
        private void Reword(Node node, string expected)
        {
            if (_byNode.TryGetValue(node, out var entry) && entry.Error is { } error && entry.Diagnostic != null)
            {
                var found = error.Message.Substring(("Expected " + error.Expected + ", found ").Length);
                entry.Diagnostic = Syntax(entry.Diagnostic.Span, $"Expected {expected}, found {found}");
            }
        }

        private RulesGrammar.Diagnostic? ErrorOf(Node node) => _byNode.TryGetValue(node, out var entry) ? entry.Error : null;

        /// <summary>
        /// For a line that didn't parse, reports what is wrong with it as the line its first
        /// token starts, in place of its being out of place: the line is read by its first token.
        /// </summary>
        private void ReadByFirstToken(Node node)
        {
            if (node.Kind == Kind.Error && _byNode.TryGetValue(node, out var entry) && entry.Diagnostic != null && entry.Error?.Inner is { } inner
                && entry.Error.Span.Start == FirstToken(node).Span.Start)
            {
                entry.Diagnostic = Syntax(inner.Span, inner.Message);
            }
        }

        /// <summary>Whether a line or block failed: it holds a line the parser couldn't read or read out of place.</summary>
        private bool Failed(Node node)
        {
            foreach (var child in node.Children)
            {
                if (child is Node inner
                    && ((inner.Kind == Kind.Error && !_structural.Contains(inner))
                        || (inner.Kind == Kind.Misplaced && !_accepted.Contains(inner))
                        || Failed(inner)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Names in conditions that need a dot: a lone wildcard, or a generic name that isn't
        /// qualified. The grammar reads both as a pattern and expects the dot after them.
        /// </summary>
        private void CheckDottedNames()
        {
            foreach (var entry in _entries)
            {
                if (entry.Error is not { Expected: "'.'" } error || entry.Diagnostic == null || error.Token == 0)
                {
                    continue;
                }

                var before = _tokens[error.Token - 1];
                var start = error.Token - 1;
                if (before.IsPunctuation(">"))
                {
                    var depth = 0;
                    for (; start >= 0; start--)
                    {
                        depth += _tokens[start].IsPunctuation(">") ? 1 : _tokens[start].IsPunctuation("<") ? -1 : 0;
                        if (depth == 0)
                        {
                            break;
                        }
                    }

                    start--;
                }

                if (start < 0 || start > 0 && _tokens[start - 1].IsPunctuation("."))
                {
                    continue;
                }

                var first = _tokens[start];
                if (first.IsPunctuation("*") || first.IsPunctuation("**"))
                {
                    entry.Diagnostic = Syntax(first.Span, $"'{first.Text}' needs a dotted name, as in '**.Main'; use 'any' to match every symbol");
                }
                else if (first.Kind == TokenKind.Identifier && start + 1 < error.Token && _tokens[start + 1].IsPunctuation("<"))
                {
                    entry.Diagnostic = Syntax(first.Span, $"'{first.Text}' is not qualified; write its full name, or 'is {first.Text}<…>'");
                }
            }
        }

        // ------------------------------------------------------------ tree helpers

        /// <summary>A misplaced line's own node, and the Misplaced node around it.</summary>
        private static (Node Node, Node? Misplaced) Unwrap(Node node)
        {
            node = Lift(node);
            return node.Kind == Kind.Misplaced && node.Children.OfType<Node>().FirstOrDefault() is { } inner ? (inner, node) : (node, null);
        }

        /// <summary>
        /// For a line that failed after it read a part of the grammar, as a setting with more
        /// after it: that part, which the line is read as. Otherwise the line itself.
        /// </summary>
        private static Node Partial(Node line) =>
            line.Kind == Kind.Error && line.Children.Count > 0 && line.Children[0] is Node { Kind: not (Kind.Error or Kind.Misplaced) } read
                ? read
                : line;

        /// <summary>
        /// The Error or Misplaced node a line's node holds when the line was recovered inside
        /// it, as an Example holding the ExampleCase that failed.
        /// </summary>
        private static Node Lift(Node node) =>
            node.Children.Count == 1 && node.Children[0] is Node { Kind: Kind.Error or Kind.Misplaced } inner ? inner : node;

        private static Leaf? FirstLeaf(Node node)
        {
            foreach (var child in node.Children)
            {
                var leaf = child as Leaf ?? (child is Node inner ? FirstLeaf(inner) : null);
                if (leaf != null)
                {
                    return leaf;
                }
            }

            return null;
        }

        private static Token FirstToken(Node node) => FirstLeaf(node)!.Token;

        private static IEnumerable<Leaf> Leaves(Node node) =>
            node.Children.SelectMany(c => c is Node inner ? Leaves(inner) : new[] { (Leaf)c });

        private static Token? TokenOf(Node node, string terminal) => node.Find(terminal)?.Token;

        /// <summary>The token the node holds for <paramref name="terminal"/>, where the grammar requires one.</summary>
        private static Token RequiredToken(Node node, string terminal) => node.Find(terminal)!.Token;

        private static Node? Child(Node node, Kind kind) => node.Nodes(kind).FirstOrDefault();

        /// <summary>The start of the first token at or after <paramref name="position"/>: where a missing part is.</summary>
        private int NextStart(int position)
        {
            foreach (var token in _tokens)
            {
                if (token.Span.Start >= position)
                {
                    return token.Span.Start;
                }
            }

            return position;
        }

        private static Token Missing(TokenKind kind, int position) => new Token(kind, "", new TextSpan(position, 0));

        // ------------------------------------------------------------ file

        /// <summary>
        /// File ::= ( Header ( NEWLINE FileBody )? | FileBody )?: the header, the usings and
        /// items of the file's body, and the lines the parser couldn't read, in order.
        /// </summary>
        private static IEnumerable<Node> FileLines(Node file)
        {
            foreach (var child in file.Children.OfType<Node>())
            {
                if (child.Kind == Kind.FileBody)
                {
                    foreach (var line in child.Children.OfType<Node>())
                    {
                        yield return line;
                    }
                }
                else
                {
                    yield return child;
                }
            }
        }

        // Header ::= 'namespace' QualifiedName ( 'version' Integer )? | 'version' Integer
        private static (QualifiedNameSyntax? Name, Token? Version) Header(Node node) =>
            (Child(node, Kind.QualifiedName) is { } name ? QualifiedName(name) : null, TokenOf(node, "Integer"));

        /// <summary>A header that didn't parse: the parts it has, and an empty name part where one is missing.</summary>
        private (QualifiedNameSyntax? Name, Token? Version) BrokenHeader(Node node)
        {
            var tokens = Leaves(node).Select(l => l.Token).ToList();
            if (tokens[0].IsKeyword("version"))
            {
                return (null, tokens.Count > 1 && tokens[1].Kind == TokenKind.Integer ? tokens[1] : Missing(TokenKind.Integer, tokens[0].Span.End));
            }

            var i = 1;
            var end = tokens[0].Span.End;
            var nameStart = NextStart(end);
            var parts = ImmutableArray.CreateBuilder<Token>();
            while (true)
            {
                if (i < tokens.Count && tokens[i].Kind == TokenKind.Identifier)
                {
                    parts.Add(tokens[i]);
                    end = tokens[i++].Span.End;
                }
                else
                {
                    parts.Add(Missing(TokenKind.Identifier, end));
                    break;
                }

                if (i < tokens.Count && tokens[i].IsPunctuation("."))
                {
                    end = tokens[i++].Span.End;
                    continue;
                }

                break;
            }

            var name = new QualifiedNameSyntax(parts.ToImmutable(), TextSpan.FromBounds(nameStart, Math.Max(nameStart, end)));
            Token? version = null;
            if (i < tokens.Count && tokens[i].IsKeyword("version"))
            {
                version = i + 1 < tokens.Count && tokens[i + 1].Kind == TokenKind.Integer ? tokens[i + 1] : Missing(TokenKind.Integer, tokens[i].Span.End);
            }

            return (name, version);
        }

        // QualifiedName ::= Identifier ( '.' Identifier )*
        private static QualifiedNameSyntax QualifiedName(Node node) =>
            new QualifiedNameSyntax(node.FindAll("Identifier").Select(l => l.Token).ToImmutableArray(), node.Span);

        // Using ::= 'using' ( Identifier '=' )? QualifiedName
        private static UsingSyntax Using(Node node) =>
            new UsingSyntax(TokenOf(node, "Identifier"), QualifiedName(Child(node, Kind.QualifiedName)!), node.Span);

        // Item ::= Selector | Prelude | Target | Rule
        /// <returns>Null when the item didn't parse.</returns>
        private ItemSyntax? Item(Node node)
        {
            var inner = node.Kind == Kind.Item ? Unwrap(node.Children.OfType<Node>().First()).Node : node;
            return inner.Kind switch
            {
                Kind.Selector => Selector(inner),
                Kind.Prelude => new PreludeSyntax(TokenOf(inner, "String"), RequiredToken(inner, "CodeBlock"), inner.Span),
                Kind.Target => new TargetSyntax(RequiredToken(inner, "String"), inner.Span),
                Kind.Rule => Rule(inner),
                Kind.Error => BrokenItem(inner),
                _ => null,
            };
        }

        /// <summary>
        /// A line the parser couldn't read as an item. A selector or rule keeps its name, so
        /// that what refers to it, or defines it again, is checked; it has an error for the
        /// rest. A rule whose ID is malformed reports the ID, the first mistake on the line,
        /// in place of what the parser expected after it.
        /// </summary>
        private ItemSyntax? BrokenItem(Node node)
        {
            var leaves = Leaves(node).Take(3).Select(l => l.Token).ToList();
            if (leaves.Count == 0)
            {
                return null;
            }

            var keyword = leaves[0];
            var name = leaves.Count > 1 && leaves[1].Kind == TokenKind.Identifier ? leaves[1] : Missing(TokenKind.Identifier, keyword.Span.End);
            if (keyword.IsKeyword("selector"))
            {
                var start = NextStart(name.Span.End);
                return new SelectorSyntax(name, new ErrorConditionSyntax(TextSpan.FromBounds(start, Math.Max(start, node.Span.End))), ImmutableArray<ExampleSyntax>.Empty, node.Span);
            }

            if (!keyword.IsKeyword("rule"))
            {
                return null;
            }

            if (name.Text.Length > 0 && !RuleIdPattern.IsMatch(name.Text))
            {
                foreach (var entry in _entries.Where(e => e.Start > name.Span.Start && e.Start <= node.Span.End))
                {
                    entry.Diagnostic = null;
                }

                Report(name.Span, $"Rule ID '{name.Text}' must be upper-case letters and digits, ending in a digit (e.g. ARCH001)");
            }

            var title = leaves.Count > 2 && leaves[2].Kind == TokenKind.String ? leaves[2] : Missing(TokenKind.String, name.Span.End);
            var body = new RuleBodySyntax(null, ImmutableArray<FixSyntax>.Empty, ImmutableArray<ExampleSyntax>.Empty, new TextSpan(node.Span.End, 0));
            return new RuleSyntax(name, title, ImmutableArray<SettingSyntax>.Empty, body, node.Span);
        }

        // Selector ::= 'selector' Identifier ( Line SelectorBlock? | SelectorBlock )
        private SelectorSyntax Selector(Node node)
        {
            var keyword = FirstToken(node);
            var name = TokenOf(node, "Identifier") ?? Missing(TokenKind.Identifier, keyword.Span.End);
            var examples = ImmutableArray.CreateBuilder<ExampleSyntax>();
            var header = TokenOf(node, "Identifier") == null ? HeaderError(node) : null;
            var condition = Conditions(node, header?.Span.End ?? name.Span.End, examples, header);
            return new SelectorSyntax(name, condition, examples.ToImmutable(), node.Span);
        }

        // ------------------------------------------------------------ rules

        // Rule ::= 'rule' Identifier String INDENT ( Setting NEWLINE )* ( RuleBody | RuleCase ( NEWLINE RuleCase )+ ) DEDENT
        private RuleSyntax Rule(Node node)
        {
            var reports = _reports;
            var keyword = FirstToken(node);
            var header = HeaderError(node);
            var id = TokenOf(node, "Identifier") ?? Missing(TokenKind.Identifier, keyword.Span.End);
            var title = TokenOf(node, "String") ?? Missing(TokenKind.String, id.Span.End);
            var failed = header != null;
            if (id.Text.Length > 0 && !RuleIdPattern.IsMatch(id.Text))
            {
                // What else is wrong with the line would be a second error on it.
                if (header != null)
                {
                    Drop(header);
                }

                Report(id.Span, $"Rule ID '{id.Text}' must be upper-case letters and digits, ending in a digit (e.g. ARCH001)");
                failed = true;
            }

            var settings = ImmutableArray.CreateBuilder<SettingSyntax>();
            var body = new BodyState("A rule");
            var cases = ImmutableArray.CreateBuilder<CaseSyntax>();

            // A 'case' line makes the rule one with cases, whether or not it parsed.
            var withCases = false;
            foreach (var line in BlockLines(node))
            {
                var (inner, misplaced) = Unwrap(line);
                if (Structural(inner) || FirstLeaf(line)?.Token is not { } first)
                {
                    continue;
                }

                // The node that holds the parser's error for the line, if it has one.
                var at = misplaced ?? inner;
                var before = _reports;
                var lineFailed = inner.Kind == Kind.Error || Failed(line);
                inner = Partial(inner);
                if (IsSetting(first))
                {
                    ReadByFirstToken(at);
                    if (inner.Kind == Kind.Setting)
                    {
                        DropMisplaced(misplaced);
                        var setting = Setting(inner);
                        settings.Add(setting);
                        if ((body.Started || withCases) && !lineFailed)
                        {
                            Report(setting.Keyword.Span, withCases ? "Settings come before the cases" : "Settings come before the effect");
                        }
                    }
                }
                else if (first.IsKeyword("case"))
                {
                    if (body.Started)
                    {
                        Replace(at, first.Span, "A rule has one effect or two or more cases, not both");
                    }
                    else
                    {
                        withCases = true;
                        if (inner.Kind == Kind.RuleCase)
                        {
                            DropMisplaced(misplaced);
                            cases.Add(Case(inner));
                        }
                        else
                        {
                            ReadByFirstToken(at);
                        }
                    }
                }
                else if (first.IsKeyword("becomes"))
                {
                    Replace(at, first.Span, BecomesOutsideFix);
                }
                else if (withCases)
                {
                    Replace(at, first.Span, "In a rule with cases, effects, fixes and examples go inside a case");
                }
                else if (StartsBodyLine(first))
                {
                    DropMisplaced(misplaced);
                    ReadByFirstToken(at);
                    BodyLine(body, inner, lineFailed);
                }
                else
                {
                    Reword(at, "a setting, an effect ('forbid', 'require' or 'restrict'), 'case', 'fix' or an example");
                }

                Settle(misplaced, before);
            }

            failed = failed || _reports != reports || Failed(node);
            if (cases.Count == 1 && !failed)
            {
                Report(cases[0].Keyword.Span, "A rule with cases needs two or more; move this case's lines into the rule");
            }

            if (cases.Count == 0 && body.Effect == null && !failed)
            {
                Report(id.Span, $"Rule {id.Text} has no effect; add a 'forbid', 'require' or 'restrict' line");
            }

            var end = node.Span.End;
            RuleContentSyntax content = cases.Count == 0
                ? body.Build(end)
                : new RuleCasesSyntax(cases.ToImmutable(), TextSpan.FromBounds(cases[0].Span.Start, end));
            return new RuleSyntax(id, title, settings.ToImmutable(), content, node.Span);
        }

        /// <summary>The Error node of a line's first part, before the block indented under it.</summary>
        private static Node? HeaderError(Node node)
        {
            foreach (var child in node.Children)
            {
                if (child is Leaf { Terminal: "INDENT" })
                {
                    return null;
                }

                if (child is Node { Kind: Kind.Error } error)
                {
                    return error;
                }
            }

            return null;
        }

        /// <summary>
        /// An error where a block ended before what it needs: the rule's effect, or a second
        /// case. The builder reports those in its own words.
        /// </summary>
        private bool Structural(Node node)
        {
            if (node.Kind != Kind.Error || node.Children.Count != 0 || ErrorOf(node) is not { } error
                || _tokens[error.Token].Kind is not (TokenKind.Dedent or TokenKind.EndOfFile))
            {
                return false;
            }

            _structural.Add(node);
            Drop(node);
            return true;
        }

        /// <summary>
        /// A misplaced line the builder took without a message of its own is a line in its
        /// place, and doesn't count as a failure.
        /// </summary>
        private void Settle(Node? misplaced, int reports)
        {
            if (misplaced != null && _reports == reports && !(_byNode.TryGetValue(misplaced, out var entry) && entry.Diagnostic != null))
            {
                _accepted.Add(misplaced);
            }
        }

        private const string BecomesOutsideFix = "Only an example inside a 'fix' has a 'becomes' block; indent the example under the fix it shows";

        private static bool IsSetting(Token token) =>
            token.Kind == TokenKind.Keyword && token.Text is "severity" or "category" or "message" or "because" or "help";

        private static bool StartsBodyLine(Token token) =>
            token.Kind == TokenKind.Keyword && token.Text is "forbid" or "require" or "restrict" or "fix" or "example" or "nonexample";

        /// <summary>
        /// The lines of a rule's or case's block, in order: settings, cases, the lines of its
        /// body, and the lines the parser couldn't read or read out of place.
        /// </summary>
        private static IEnumerable<Node> BlockLines(Node node)
        {
            var inBlock = false;
            foreach (var child in node.Children)
            {
                if (child is Leaf leaf)
                {
                    inBlock |= leaf.Terminal == "INDENT";
                    continue;
                }

                var inner = (Node)child;
                if (!inBlock)
                {
                    continue;
                }

                if (inner.Kind == Kind.RuleBody)
                {
                    foreach (var line in inner.Children.OfType<Node>())
                    {
                        yield return line;
                    }
                }
                else
                {
                    yield return inner;
                }
            }
        }

        /// <summary>The lines of a RuleBody as they are read.</summary>
        private sealed class BodyState
        {
            public BodyState(string owner) => Owner = owner;

            /// <summary>"A rule" or "A case", for messages.</summary>
            public string Owner { get; }

            public int Start { get; set; } = -1;

            public bool Started => Start >= 0;

            public EffectSyntax? Effect { get; set; }

            public ImmutableArray<FixSyntax>.Builder Fixes { get; } = ImmutableArray.CreateBuilder<FixSyntax>();

            public ImmutableArray<ExampleSyntax>.Builder Examples { get; } = ImmutableArray.CreateBuilder<ExampleSyntax>();

            public RuleBodySyntax Build(int end) =>
                new RuleBodySyntax(Effect, Fixes.ToImmutable(), Examples.ToImmutable(), TextSpan.FromBounds(Started ? Start : end, end));
        }

        // RuleBody ::= Effect ( NEWLINE Example )* ( NEWLINE Fix )*
        /// <summary>One line of a RuleBody, in the order the lines stand. A part out of order is reported and kept.</summary>
        private void BodyLine(BodyState body, Node line, bool lineFailed)
        {
            var start = line.Span.Start;
            switch (line.Kind)
            {
                case Kind.Effect:
                case Kind.Error when FirstToken(line) is { Kind: TokenKind.Keyword, Text: "forbid" or "require" or "restrict" }:
                    body.Start = body.Started ? body.Start : start;
                    var effect = line.Kind == Kind.Effect ? Effect(line) : BrokenEffect(line);
                    if (body.Effect != null)
                    {
                        if (!lineFailed)
                        {
                            Report(effect.Verb.Span, body.Owner == "A rule"
                                ? "A rule has one effect; for several checks under one ID, use 'case' blocks"
                                : "A case has one effect");
                        }
                    }
                    else
                    {
                        body.Effect = effect;
                    }

                    break;
                case Kind.Fix:
                    var misplacedFix = body.Effect == null;
                    if (Fix(line) is not { } fix)
                    {
                        // The fix's first line didn't parse; it is only its error.
                        body.Start = body.Started ? body.Start : start;
                        break;
                    }

                    body.Start = body.Started ? body.Start : start;
                    body.Fixes.Add(fix);
                    if (misplacedFix && !lineFailed)
                    {
                        Report(FirstToken(line).Span, "Fixes come after the effect and its examples");
                    }

                    break;
                case Kind.Example:
                    body.Start = body.Started ? body.Start : start;
                    var afterFix = body.Fixes.Count > 0;
                    body.Examples.Add(Example(line));
                    if (body.Effect == null && !lineFailed)
                    {
                        Report(FirstToken(line).Span, "Examples come after the effect");
                    }
                    else if (afterFix && !lineFailed)
                    {
                        Report(FirstToken(line).Span, $"{body.Owner}'s examples come before its fixes; an example of a fix goes inside the fix, with a 'becomes' block");
                    }

                    break;
                case Kind.Error:
                    body.Start = body.Started ? body.Start : start;
                    break;
            }
        }

        // RuleCase ::= 'case' INDENT ( 'message' String NEWLINE )? RuleBody DEDENT
        private CaseSyntax Case(Node node)
        {
            var reports = _reports;
            var keyword = FirstToken(node);
            SettingSyntax? message = null;
            var body = new BodyState("A case");

            // The message the grammar allows is part of the case's node; it is read as a setting line.
            var messageKeyword = node.Find("'message'");
            if (messageKeyword != null && TokenOf(node, "String") is { } value)
            {
                message = new SettingSyntax(messageKeyword.Token, value, TextSpan.FromBounds(messageKeyword.Span.Start, value.Span.End));
            }

            // Without its string, what follows 'message' is the error for the message line.
            var brokenMessage = messageKeyword != null && message == null
                ? node.Children.SkipWhile(c => c != messageKeyword).Skip(1).FirstOrDefault() as Node
                : null;
            foreach (var line in BlockLines(node))
            {
                if (line == brokenMessage)
                {
                    continue;
                }

                var (inner, misplaced) = Unwrap(line);
                if (Structural(inner) || FirstLeaf(line)?.Token is not { } first)
                {
                    continue;
                }

                var at = misplaced ?? inner;
                var before = _reports;
                var lineFailed = inner.Kind == Kind.Error || Failed(line);
                inner = Partial(inner);
                if (IsSetting(first) && first.Text != "message")
                {
                    Replace(at, first.Span, $"A case may set only 'message'; '{first.Text}' belongs to the rule");
                }
                else if (IsSetting(first))
                {
                    ReadByFirstToken(at);
                    if (inner.Kind == Kind.Setting)
                    {
                        DropMisplaced(misplaced);
                        var setting = Setting(inner);
                        var again = message != null || body.Started;
                        message ??= setting;
                        if (again && !lineFailed)
                        {
                            Report(setting.Keyword.Span, "A case's 'message' comes once, before its effect");
                        }
                    }
                }
                else if (StartsBodyLine(first))
                {
                    DropMisplaced(misplaced);
                    ReadByFirstToken(at);
                    BodyLine(body, inner, lineFailed);
                }
                else if (first.IsKeyword("becomes"))
                {
                    Replace(at, first.Span, BecomesOutsideFix);
                }
                else
                {
                    Reword(at, "an effect ('forbid', 'require' or 'restrict'), 'fix' or an example");
                }

                Settle(misplaced, before);
            }

            if (body.Effect == null && _reports == reports && !Failed(node))
            {
                Report(keyword.Span, "This case has no effect; add a 'forbid', 'require' or 'restrict' line");
            }

            return new CaseSyntax(keyword, message, body.Build(node.Span.End), node.Span);
        }

        // Setting ::= 'severity' Severity | 'category' String | 'message' String | 'because' String | 'help' String
        private static SettingSyntax Setting(Node node)
        {
            var keyword = FirstToken(node);
            var value = keyword.Text == "severity" ? FirstToken(Child(node, Kind.Severity)!) : RequiredToken(node, "String");
            return new SettingSyntax(keyword, value, TextSpan.FromBounds(keyword.Span.Start, value.Span.End));
        }

        // Effect ::= ( 'forbid' | 'require' | 'restrict' ) Body
        private EffectSyntax Effect(Node node)
        {
            var verb = FirstToken(node);
            return new EffectSyntax(verb, Conditions(Child(node, Kind.Body)!, verb.Span.End, examples: null), node.Span);
        }

        /// <summary>An effect whose first line didn't parse: its verb, and an error for its conditions.</summary>
        private EffectSyntax BrokenEffect(Node error)
        {
            var verb = FirstToken(error);
            var start = NextStart(verb.Span.End);
            return new EffectSyntax(verb, new ErrorConditionSyntax(TextSpan.FromBounds(start, Math.Max(start, error.Span.End))), error.Span);
        }

        // ------------------------------------------------------------ conditions

        /// <summary>
        /// Body ::= Line Block? | Block, and for a selector, Line SelectorBlock? | SelectorBlock.
        /// The lines are joined by AND; an `in` or `to` takes the rest of the body. A
        /// line that fails becomes an ErrorConditionSyntax.
        /// </summary>
        /// <param name="node">The node holding the body's first line and block.</param>
        /// <param name="after">The end of the token before the body.</param>
        /// <param name="examples">Where a selector's examples go; null where examples aren't allowed.</param>
        /// <param name="header">The error in a selector's first part, which isn't one of its conditions.</param>
        private ConditionSyntax Conditions(Node node, int after, ImmutableArray<ExampleSyntax>.Builder? examples, Node? header = null)
        {
            var start = NextStart(after);
            var reports = _reports;
            var segments = new List<object>();
            Node? line = null;
            Node? broken = null;
            Node? block = null;
            foreach (var child in node.Children.OfType<Node>())
            {
                switch (child.Kind)
                {
                    case Kind.Line:
                        line = child;
                        break;
                    case Kind.Error when block == null && child != header:
                        broken = child;
                        break;
                    case Kind.Block:
                    case Kind.SelectorBlock:
                        block = child;
                        break;
                }
            }

            if (broken != null)
            {
                var from = line?.Span.Start ?? start;
                segments.Add((ConditionSyntax)new ErrorConditionSyntax(TextSpan.FromBounds(from, Math.Max(from, broken.Span.End))));
            }
            else if (line != null)
            {
                Segments(line, segments);
            }

            if (block != null)
            {
                foreach (var child in block.Children.OfType<Node>())
                {
                    var (inner, misplaced) = Unwrap(child);
                    if (inner.Kind == Kind.SelectorItem)
                    {
                        inner = inner.Children.OfType<Node>().First();
                    }

                    switch (inner.Kind)
                    {
                        case Kind.Line when misplaced == null && Child(inner, Kind.Error) == null:
                            Segments(inner, segments);
                            if (examples != null && examples.Count > 0 && !Failed(inner))
                            {
                                Report(FirstToken(inner).Span, "A selector's conditions come before its examples");
                            }

                            break;
                        case Kind.Example when examples != null && misplaced == null:
                            examples.Add(Example(inner));
                            break;
                        default:
                            if (examples != null && FirstLeaf(child)?.Token is { } becomes && becomes.IsKeyword("becomes"))
                            {
                                Replace(misplaced ?? inner, becomes.Span, BecomesOutsideFix);
                            }
                            else if (examples == null || !(FirstToken(child).IsKeyword("example") || FirstToken(child).IsKeyword("nonexample")))
                            {
                                segments.Add((ConditionSyntax)new ErrorConditionSyntax(child.Span));
                            }

                            break;
                    }
                }
            }

            if (segments.Count == 0)
            {
                if (_reports == reports && !Failed(node))
                {
                    Report(new TextSpan(start, 0), "Expected at least one condition before the examples");
                }

                segments.Add((ConditionSyntax)new ErrorConditionSyntax(new TextSpan(start, 0)));
            }

            return Build(segments, 0);
        }

        /// <summary>
        /// Line ::= OrExpr Locate? | Locate, and Locate ::= ( 'in' | 'to' ) OrExpr Locate?.
        /// Adds the line to <paramref name="segments"/>: conditions, and the `in` and `to`
        /// keywords between them.
        /// </summary>
        private void Segments(Node line, List<object> segments)
        {
            foreach (var child in line.Children.OfType<Node>())
            {
                if (child.Kind == Kind.OrExpr)
                {
                    segments.Add(Or(child));
                }
                else if (child.Kind == Kind.Locate)
                {
                    segments.Add(FirstToken(child));
                    Segments(child, segments);
                }
            }
        }

        /// <summary>Joins segments by AND; a locate keyword takes every segment after it as its operand.</summary>
        private static ConditionSyntax Build(List<object> segments, int from)
        {
            var operands = ImmutableArray.CreateBuilder<ConditionSyntax>();
            for (var i = from; i < segments.Count; i++)
            {
                if (segments[i] is Token keyword)
                {
                    var operand = Build(segments, i + 1);
                    operands.Add(new LocateConditionSyntax(keyword, operand, TextSpan.FromBounds(keyword.Span.Start, operand.Span.End)));
                    break;
                }

                // Juxtaposed conditions on one line join the lines' AND, so `type X` then `to Y` is all(type, X, to Y).
                var condition = (ConditionSyntax)segments[i];
                if (condition.Value is AllConditionSyntax all)
                {
                    operands.AddRange(all.Operands);
                }
                else
                {
                    operands.Add(condition);
                }
            }

            return operands.Count == 1
                ? operands[0]
                : new AllConditionSyntax(operands.ToImmutable(), TextSpan.FromBounds(operands[0].Span.Start, operands[operands.Count - 1].Span.End));
        }

        // OrExpr ::= Term ( 'or' Term )*
        private ConditionSyntax Or(Node node)
        {
            var terms = node.Nodes(Kind.Term).Select(Term).ToImmutableArray();
            return terms.Length == 1 ? terms[0] : new EitherConditionSyntax(terms, node.Span);
        }

        // Term ::= Factor+
        private ConditionSyntax Term(Node node)
        {
            var all = node.Nodes(Kind.Factor).ToList();
            var factors = ImmutableArray.CreateBuilder<ConditionSyntax>();
            foreach (var factor in all)
            {
                if (all.Count > 1 && DroppedAt(factor) is { } at)
                {
                    // `at` was dropped from the language; the grammar reads it as a name. Report it
                    // once its line parses, and read on as if it weren't there.
                    if (!Failed(node))
                    {
                        Report(at.Span, "Leave out 'at': an effect's conditions on an attribute, modifier, name or file already test the declaration it's on");
                    }

                    continue;
                }

                factors.Add(Factor(factor));
            }

            return factors.Count == 1 ? factors[0] : new AllConditionSyntax(factors.ToImmutable(), node.Span);
        }

        /// <summary>The token of a factor that is the dropped word `at`, read as a name.</summary>
        private static Token? DroppedAt(Node factor) =>
            factor.Children.Count == 1 && factor.Children[0] is Node { Kind: Kind.Primary } primary
                && primary.Children.Count == 1 && primary.Children[0] is Leaf { Terminal: "Identifier", Token.Text: "at" } leaf
                ? leaf.Token
                : null;

        // Factor ::= 'not' Factor | Primary
        private ConditionSyntax Factor(Node node) =>
            Child(node, Kind.Factor) is { } operand
                ? new NotConditionSyntax(Factor(operand), node.Span)
                : Primary(Child(node, Kind.Primary)!);

        private ConditionSyntax Primary(Node node)
        {
            var span = node.Span;
            if (node.Children[0] is Node first)
            {
                switch (first.Kind)
                {
                    case Kind.Pattern:
                        return new PatternConditionSyntax(Pattern(first), span);
                    case Kind.SymbolKind:
                        return new KeywordConditionSyntax(string.Join(" ", first.Children.OfType<Leaf>().Select(l => l.Token.Text)), span);
                    case Kind.Modifier:
                        return new KeywordConditionSyntax(FirstToken(first).Text, span);
                    default:
                        return NameTest(first);
                }
            }

            var leaf = (Leaf)node.Children[0];
            var token = leaf.Token;
            switch (leaf.Terminal == "Identifier" ? "" : token.Text)
            {
                case "(":
                    var segments = new List<object>();
                    Segments(Child(node, Kind.Line)!, segments);
                    return Build(segments, 0);
                case "is":
                    return new IsConditionSyntax(TypeRef(Child(Child(node, Kind.SymbolRef)!, Kind.TypeRef)!), span);
                case "derives":
                case "implements":
                case "returns":
                    return new RelationConditionSyntax(token, Factor(Child(node, Kind.Factor)!), span);
                case "parameters":
                    return new ParametersConditionSyntax(
                        node.Find("'contains'") != null,
                        Child(node, Kind.ParameterList)!.Nodes(Kind.TypeRef).Select(TypeRef).ToImmutableArray(),
                        span);
                case "nested":
                case "any":
                    return new KeywordConditionSyntax(token.Text, span);
                case "assembly":
                    return new AssemblyConditionSyntax(Pattern(Child(node, Kind.AssemblyName)!), span);
                case "attribute":
                    return new AttributeConditionSyntax(TypeRef(Child(node, Kind.TypeRef)!), span);
                case "modifier":
                    return new ModifierConditionSyntax(FirstToken(Child(node, Kind.Modifier)!), span);
                case "file":
                    return new FileConditionSyntax(RequiredToken(node, "String"), span);
                case "either":
                case "neither":
                    var operands = Operands(Child(node, Kind.Block)!);
                    return token.Text == "either"
                        ? new EitherConditionSyntax(operands, span)
                        : new NeitherConditionSyntax(operands, span);
                case "custom":
                    return new CustomConditionSyntax(RequiredToken(node, "Identifier"), span);
                default:
                    // Identifier: a selector, or a C# type keyword.
                    return CSharpTypes.Contains(token.Text)
                        ? new IsConditionSyntax(new TypeRefSyntax(ImmutableArray.Create(new NamePartSyntax(token, 0, ImmutableArray<TypeRefSyntax>.Empty, span)), span), span)
                        : new SelectorReferenceSyntax(token, span);
            }
        }

        /// <summary>The lines of an `either` or `neither` block: one operand each.</summary>
        private ImmutableArray<ConditionSyntax> Operands(Node block)
        {
            var operands = ImmutableArray.CreateBuilder<ConditionSyntax>();
            foreach (var line in block.Children.OfType<Node>())
            {
                if (line.Kind == Kind.Line && Child(line, Kind.Error) == null)
                {
                    var segments = new List<object>();
                    Segments(line, segments);
                    operands.Add(Build(segments, 0));
                }
                else
                {
                    operands.Add(new ErrorConditionSyntax(line.Span));
                }
            }

            return operands.ToImmutable();
        }

        // NameTest ::= 'prefix' StringSet | 'suffix' StringSet | 'case' Case | 'word' StringSet
        private static NameTestSyntax NameTest(Node node)
        {
            var keyword = FirstToken(node);
            var values = keyword.Text == "case"
                ? ImmutableArray.Create(FirstToken(Child(node, Kind.Case)!))
                : Child(node, Kind.StringSet)!.FindAll("String").Select(l => l.Token).ToImmutableArray();
            return new NameTestSyntax(keyword, values, node.Span);
        }

        // Pattern ::= PatternPart ( '.' PatternPart )+, and AssemblyName ::= PatternPart ( '.' PatternPart )*
        private static PatternSyntax Pattern(Node node) =>
            new PatternSyntax(
                node.Nodes(Kind.PatternPart)
                    .Select(part => part.Children[0] is Leaf wildcard
                        ? new PatternPartSyntax(null, wildcard.Token, part.Span)
                        : new PatternPartSyntax(NamePart((Node)part.Children[0]), null, part.Span))
                    .ToImmutableArray(),
                node.Span);

        // TypeRef ::= NamePart ( '.' NamePart )*
        private static TypeRefSyntax TypeRef(Node node) =>
            new TypeRefSyntax(node.Nodes(Kind.NamePart).Select(NamePart).ToImmutableArray(), node.Span);

        // NamePart ::= Identifier GenericSuffix?
        // GenericSuffix ::= '<' ','* '>' | '<' TypeRef ( ',' TypeRef )* '>'
        private static NamePartSyntax NamePart(Node node)
        {
            var name = RequiredToken(node, "Identifier");
            if (Child(node, Kind.GenericSuffix) is not { } suffix)
            {
                return new NamePartSyntax(name, 0, ImmutableArray<TypeRefSyntax>.Empty, node.Span);
            }

            var arguments = suffix.Nodes(Kind.TypeRef).Select(TypeRef).ToImmutableArray();
            var arity = arguments.Length > 0 ? 0 : 1 + suffix.FindAll("','").Count();
            return new NamePartSyntax(name, arity, arguments, node.Span);
        }

        // ------------------------------------------------------------ fixes

        // Fix ::= 'fix' String FixBody?
        // FixBody ::= INDENT FixAction ( NEWLINE FixAction )* ( NEWLINE FixExample )* DEDENT
        //           | INDENT FixExample ( NEWLINE FixExample )* DEDENT
        /// <returns>Null when the fix's first line didn't parse.</returns>
        private FixSyntax? Fix(Node node)
        {
            if (HeaderError(node) != null)
            {
                return null;
            }

            ImmutableArray<FixActionSyntax>.Builder? actions = null;
            var examples = ImmutableArray.CreateBuilder<FixExampleSyntax>();
            var exampleFailed = false;
            foreach (var line in FixLines(node))
            {
                var (inner, misplaced) = Unwrap(line);
                if (Structural(inner) || FirstLeaf(line)?.Token is not { } first)
                {
                    continue;
                }

                var at = misplaced ?? inner;
                if (first.IsKeyword("nonexample"))
                {
                    Replace(at, first.Span, "A fix's examples show what it writes, so a fix has no nonexamples; put the nonexample in the rule");
                    continue;
                }

                if (first.IsKeyword("becomes") && exampleFailed)
                {
                    // The 'becomes' block of an example whose first part failed: that example's error covers it.
                    Drop(at);
                    exampleFailed = false;
                    continue;
                }

                exampleFailed = false;
                if (first.IsKeyword("example"))
                {
                    if (inner.Kind == Kind.FixExample)
                    {
                        DropMisplaced(misplaced);
                        examples.Add(FixExample(inner));
                    }
                    else
                    {
                        exampleFailed = true;
                    }

                    continue;
                }

                // A line that isn't an example is an action, even when it fails, so the fix isn't derived.
                actions ??= ImmutableArray.CreateBuilder<FixActionSyntax>();
                if (inner.Kind != Kind.FixAction && ErrorOf(at) is { } error && error.Span.Start == first.Span.Start)
                {
                    Reword(at, "a fix action ('add', 'remove', 'substitute', 'todo' or 'custom')");
                }
                else if (inner.Kind == Kind.FixAction)
                {
                    actions.Add(FixAction(inner));
                    if (examples.Count > 0)
                    {
                        Replace(at, first.Span, "A fix's actions come before its examples");
                    }
                    else
                    {
                        DropMisplaced(misplaced);
                    }
                }
            }

            return new FixSyntax(RequiredToken(node, "String"), actions?.ToImmutable(), examples.ToImmutable(), node.Span);
        }

        /// <summary>The lines of a fix's block: actions, examples, and the lines the parser couldn't read or read out of place.</summary>
        private static IEnumerable<Node> FixLines(Node fix)
        {
            foreach (var child in fix.Children.OfType<Node>())
            {
                if (child.Kind == Kind.FixBody)
                {
                    foreach (var line in child.Children.OfType<Node>())
                    {
                        yield return line;
                    }
                }
                else if (child.Kind is Kind.Error or Kind.Misplaced)
                {
                    yield return child;
                }
            }
        }

        private static FixActionSyntax FixAction(Node node)
        {
            var span = node.Span;
            var verb = FirstToken(node).Text;
            var second = node.Children[1];
            var target = Child(node, Kind.FixTarget) is { } on ? FixTarget(on) : Language.FixTarget.Default;
            switch (verb)
            {
                case "add" when second is Leaf { Terminal: "'attribute'" }:
                    return new AddAttributeActionSyntax(Template(Child(node, Kind.Template)!), target, span);
                case "add":
                    return new AddModifierActionSyntax(FirstToken(Child(node, Kind.Modifier)!), target, span);
                case "remove" when second is Leaf { Terminal: "'attribute'" }:
                    return new RemoveAttributeActionSyntax(TypeRef(Child(node, Kind.TypeRef)!), target, span);
                case "remove" when second is Leaf { Terminal: "'statement'" }:
                    return new RemoveStatementActionSyntax(span);
                case "remove":
                    return new RemoveModifierActionSyntax(FirstToken(Child(node, Kind.Modifier)!), target, span);
                case "substitute":
                    return new SubstituteActionSyntax(Template(Child(node, Kind.Template)!), span);
                case "todo":
                    return new TodoActionSyntax(RequiredToken(node, "String"), target, span);
                default:
                    return new CustomActionSyntax(RequiredToken(node, "Identifier"), span);
            }
        }

        // Template ::= String | CodeBlock
        private static Token Template(Node node) => FirstToken(node);

        // FixTarget ::= 'on' ( 'symbol' | 'site' | 'site' 'type' )
        private static FixTarget FixTarget(Node node) =>
            node.Find("'symbol'") != null ? Language.FixTarget.Symbol
            : node.Find("'type'") != null ? Language.FixTarget.SiteType
            : Language.FixTarget.Site;

        // ------------------------------------------------------------ examples

        // Example ::= 'example' String? FileName? CodeBlock | 'nonexample' String? FileName? CodeBlock
        private static ExampleSyntax Example(Node node)
        {
            var span = node.Span;
            var label = TokenOf(node, "String");
            var path = Child(node, Kind.FileName) is { } file ? TokenOf(file, "String") : null;
            var code = RequiredToken(node, "CodeBlock");
            return FirstToken(node).Text == "nonexample"
                ? new NonexampleSyntax(label, path, code, span)
                : new ViolationExampleSyntax(label, path, code, span);
        }

        // FixExample ::= 'example' ( String? FileName? CodeBlock | Integer ) NEWLINE 'becomes' FileName? CodeBlock
        private static FixExampleSyntax FixExample(Node node)
        {
            Token? reference = null, label = null, before = null, after = null, beforePath = null, afterPath = null;
            var becomes = false;
            foreach (var child in node.Children)
            {
                switch (child)
                {
                    case Leaf { Terminal: "Integer" } leaf:
                        reference = leaf.Token;
                        break;
                    case Leaf { Terminal: "String" } leaf:
                        label = leaf.Token;
                        break;
                    case Leaf { Terminal: "'becomes'" }:
                        becomes = true;
                        break;
                    case Leaf { Terminal: "CodeBlock" } leaf:
                        if (becomes)
                        {
                            after = leaf.Token;
                        }
                        else
                        {
                            before = leaf.Token;
                        }

                        break;
                    case Node { Kind: Kind.FileName } file:
                        if (becomes)
                        {
                            afterPath = TokenOf(file, "String");
                        }
                        else
                        {
                            beforePath = TokenOf(file, "String");
                        }

                        break;
                }
            }

            return new FixExampleSyntax(reference, label, beforePath, before, afterPath, (Token)after!, node.Span);
        }
    }
}
