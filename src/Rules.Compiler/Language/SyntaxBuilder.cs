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
using static Rules.Compiler.Language.TreeReading;

namespace Rules.Compiler.Language
{
    /// <summary>
    /// Turns the tree <see cref="RulesGrammar"/> reads into the syntax records for the file,
    /// its selectors, preludes and usings, and rewords the parser's errors. It checks
    /// <c>using</c> after an item, a dotted name where a pattern needs one, and the dropped
    /// word <c>at</c>. Rules stay the views the generator writes.
    /// </summary>
    /// <remarks>
    /// The generated parser reads a line that stands in the wrong place as the line it is
    /// (a Misplaced node), and a line it can't read as an Error node. It doesn't report a
    /// rule's, case's or fix's line out of order (<see cref="RulesGrammar"/>'s
    /// <c>ReportMisplaced</c>): the Binder reads those lines in the order they stand and says
    /// where such a line belongs.
    /// </remarks>
    internal sealed class SyntaxBuilder
    {
        private readonly IReadOnlyList<Token> _tokens;
        private readonly Node _root;
        private readonly List<RulesDiagnostic> _output;

        /// <summary>The parser's errors and the builder's, in the order they were made.</summary>
        private readonly List<Entry> _entries = new List<Entry>();

        private readonly Dictionary<Node, Entry> _byNode = new Dictionary<Node, Entry>();

        /// <summary>Error nodes the builder reports in its own words, so they don't count as failed lines.</summary>
        private readonly HashSet<Node> _structural = new HashSet<Node>();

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
                        // A header the parser stopped in keeps what it read, and ends with the Error node.
                        (name, version) = node.ErrorAtEnd() == null ? Header(node) : BrokenHeader(node);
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
                    case Kind.Using when node.ErrorAtEnd() == null:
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

        /// <summary>
        /// Whether a line or block failed: it holds a line the parser couldn't read, or one it
        /// read out of place and reported. A rule's lines out of order are the Binder's to report.
        /// </summary>
        private bool Failed(Node node)
        {
            foreach (var child in node.Children)
            {
                if (child is Node inner
                    && ((inner.Kind == Kind.Error && !_structural.Contains(inner))
                        || (inner.Kind == Kind.Misplaced && !(inner.Children.FirstOrDefault() is Node line && RulesGrammar.IsRuleLine(node.Kind, line.Kind)))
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

                // A prelude or target the parser stopped in has its error.
                Kind.Prelude or Kind.Target when inner.ErrorAtEnd() != null => null,
                Kind.Prelude => new PreludeSyntax(TokenOf(inner, "String"), RequiredToken(inner, "CodeBlock"), inner.Span),
                Kind.Target => new TargetSyntax(RequiredToken(inner, "String"), inner.Span),
                Kind.Rule => RuleItem(inner),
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
                return new SelectorSyntax(name, ErrorLine(TextSpan.FromBounds(start, Math.Max(start, node.Span.End))), ImmutableArray<RulesGrammar.ExampleSyntax>.Empty, node.Span);
            }

            if (!keyword.IsKeyword("rule"))
            {
                return null;
            }

            var title = leaves.Count > 2 && leaves[2].Kind == TokenKind.String ? leaves[2] : Missing(TokenKind.String, name.Span.End);
            return new BrokenRuleSyntax(name, title, node.Span);
        }

        // Selector ::= 'selector' Identifier ( Line SelectorBlock? | SelectorBlock )
        private SelectorSyntax Selector(Node node)
        {
            var keyword = FirstToken(node);
            var name = TokenOf(node, "Identifier") ?? Missing(TokenKind.Identifier, keyword.Span.End);
            var examples = ImmutableArray.CreateBuilder<RulesGrammar.ExampleSyntax>();
            var header = TokenOf(node, "Identifier") == null ? HeaderError(node) : null;
            var condition = Conditions(node, header?.Span.End ?? name.Span.End, examples, header);
            return new SelectorSyntax(name, condition, examples.ToImmutable(), node.Span);
        }

        // ------------------------------------------------------------ rules

        private ItemSyntax RuleItem(Node node)
        {
            RuleErrors(node);
            return new RulesGrammar.RuleSyntax(node);
        }

        // Rule ::= 'rule' Identifier String INDENT ( Setting NEWLINE )* ( RuleBody | RuleCase ( NEWLINE RuleCase )+ ) DEDENT
        /// <summary>
        /// The parser's errors in a rule's lines. A line that didn't parse reports what is wrong
        /// with it as the line its first token starts. The order of the lines is the Binder's
        /// to check.
        /// </summary>
        private void RuleErrors(Node node)
        {
            foreach (var line in BlockLines(node))
            {
                var (inner, misplaced) = Unwrap(line);
                if (Structural(inner) || FirstLeaf(line)?.Token is not { } first)
                {
                    continue;
                }

                // The node that holds the parser's error for the line, if it has one.
                var at = misplaced ?? inner;
                if (IsSetting(first) || first.IsKeyword("case") || StartsBodyLine(first))
                {
                    ReadByFirstToken(at);
                    LineErrors(inner);
                }
                else if (first.IsKeyword("becomes"))
                {
                    Replace(at, first.Span, BecomesOutsideFix);
                }
                else
                {
                    Reword(at, "a setting, an effect ('forbid', 'require' or 'restrict'), 'case', 'fix' or an example");
                }
            }
        }

        // RuleCase ::= 'case' INDENT ( 'message' String NEWLINE )? RuleBody DEDENT
        private void CaseErrors(Node node)
        {
            var brokenMessage = BrokenMessage(node);
            foreach (var line in BlockLines(node))
            {
                var (inner, misplaced) = Unwrap(line);
                if (line == brokenMessage || Structural(inner) || FirstLeaf(line)?.Token is not { } first)
                {
                    continue;
                }

                var at = misplaced ?? inner;
                if (IsSetting(first) || StartsBodyLine(first))
                {
                    ReadByFirstToken(at);
                    LineErrors(inner);
                }
                else if (first.IsKeyword("becomes"))
                {
                    Replace(at, first.Span, BecomesOutsideFix);
                }
                else
                {
                    Reword(at, "an effect ('forbid', 'require' or 'restrict'), 'fix' or an example");
                }
            }
        }

        /// <summary>The errors inside a line of a rule or case: a case's lines, an effect's conditions, a fix's lines.</summary>
        private void LineErrors(Node line)
        {
            switch (line.Kind)
            {
                case Kind.RuleCase:
                    CaseErrors(line);
                    break;
                case Kind.Effect:
                    EffectErrors(line);
                    break;
                case Kind.Fix:
                    FixErrors(line);
                    break;
            }
        }

        /// <summary>
        /// An error where a block ended before what it needs: the rule's effect, or a second
        /// case. The Binder reports those in its own words.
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

        private const string BecomesOutsideFix = "Only an example inside a 'fix' has a 'becomes' block; indent the example under the fix it shows";

        // Effect ::= ( 'forbid' | 'require' | 'restrict' ) Body
        /// <summary>Reports each dropped <c>at</c> in the lines of an effect's conditions that parsed.</summary>
        private void EffectErrors(Node effect)
        {
            if (Child(effect, Kind.Body) is not { } body)
            {
                return;
            }

            var line = Child(body, Kind.Line);
            var block = Child(body, Kind.Block);
            var broken = body.Children.OfType<Node>().Any(c => c.Kind == Kind.Error && (block == null || c.Span.Start < block.Span.Start));
            if (line != null && !broken && line.ErrorAtEnd() == null)
            {
                ReportDroppedAt(line);
            }

            foreach (var child in block?.Children.OfType<Node>() ?? Enumerable.Empty<Node>())
            {
                ReportDroppedAt(child);
            }
        }

        // ------------------------------------------------------------ conditions

        /// <summary>
        /// Body ::= Line Block? | Block, and for a selector, Line SelectorBlock? | SelectorBlock.
        /// A line that fails becomes an ErrorConditionSyntax.
        /// </summary>
        /// <param name="node">The node holding the body's first line and block.</param>
        /// <param name="after">The end of the token before the body.</param>
        /// <param name="examples">Where a selector's examples go; null where examples aren't allowed.</param>
        /// <param name="header">The error in a selector's first part, which isn't one of its conditions.</param>
        private ImmutableArray<ConditionLineSyntax> Conditions(Node node, int after, ImmutableArray<RulesGrammar.ExampleSyntax>.Builder? examples, Node? header = null)
        {
            var start = NextStart(after);
            var reports = _reports;
            var lines = ImmutableArray.CreateBuilder<ConditionLineSyntax>();
            Node? line = null;
            Node? broken = null;
            Node? block = null;
            foreach (var child in node.Children.OfType<Node>())
            {
                switch (child.Kind)
                {
                    case Kind.Line when child.ErrorAtEnd() != null:
                        // A line the parser stopped in keeps what it read, and ends with the Error node.
                        broken = child;
                        break;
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
                lines.Add(new ErrorConditionSyntax(TextSpan.FromBounds(from, Math.Max(from, broken.Span.End))));
            }
            else if (line != null)
            {
                lines.Add(new RulesGrammar.LineSyntax(line));
                ReportDroppedAt(line);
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
                        case Kind.Line when misplaced == null && inner.ErrorAtEnd() == null:
                            lines.Add(new RulesGrammar.LineSyntax(inner));
                            ReportDroppedAt(inner);
                            if (examples != null && examples.Count > 0 && !Failed(inner))
                            {
                                Report(FirstToken(inner).Span, "A selector's conditions come before its examples");
                            }

                            break;
                        case Kind.Example when examples != null && misplaced == null:
                            examples.Add(new RulesGrammar.ExampleSyntax(inner));
                            break;
                        default:
                            if (examples != null && FirstLeaf(child)?.Token is { } becomes && becomes.IsKeyword("becomes"))
                            {
                                Replace(misplaced ?? inner, becomes.Span, BecomesOutsideFix);
                            }
                            else if (examples == null || !(FirstToken(child).IsKeyword("example") || FirstToken(child).IsKeyword("nonexample")))
                            {
                                lines.Add(new ErrorConditionSyntax(child.Span));
                            }

                            break;
                    }
                }
            }

            if (lines.Count == 0)
            {
                if (_reports == reports && !Failed(node))
                {
                    Report(new TextSpan(start, 0), "Expected at least one condition before the examples");
                }

                lines.Add(new ErrorConditionSyntax(new TextSpan(start, 0)));
            }

            return lines.ToImmutable();
        }

        /// <summary>
        /// Reports each `at` in a line of conditions, in its terms and in the lines nested in it.
        /// `at` was dropped from the language; the grammar reads it as a name, and the Binder
        /// leaves it out of a term with other factors. A term's `at` is reported once the term
        /// parses; a nested line that didn't parse is its own error.
        /// </summary>
        private void ReportDroppedAt(Node node)
        {
            if (node.Kind is Kind.Error or Kind.Misplaced || (node.Kind == Kind.Line && node.ErrorAtEnd() != null))
            {
                return;
            }

            if (node.Kind == Kind.Term)
            {
                var factors = node.Nodes(Kind.Factor).ToList();
                foreach (var factor in factors)
                {
                    if (factors.Count > 1 && DroppedAt(factor) is { } at && !Failed(node))
                    {
                        Report(at.Span, "Leave out 'at': an effect's conditions on an attribute, modifier, name or file already test the declaration it's on");
                    }
                }
            }

            foreach (var child in node.Children.OfType<Node>())
            {
                ReportDroppedAt(child);
            }
        }

        /// <summary>The token of a factor that is the dropped word `at`, read as a name.</summary>
        internal static Token? DroppedAt(Node factor) =>
            factor.Children.Count == 1 && factor.Children[0] is Node { Kind: Kind.Primary } primary
                && primary.Children.Count == 1 && primary.Children[0] is Leaf { Terminal: "Identifier", Token.Text: "at" } leaf
                ? leaf.Token
                : null;

        /// <summary>Conditions that are one line that didn't parse.</summary>
        private static ImmutableArray<ConditionLineSyntax> ErrorLine(TextSpan span) =>
            ImmutableArray.Create<ConditionLineSyntax>(new ErrorConditionSyntax(span));

        // ------------------------------------------------------------ fixes

        // Fix ::= 'fix' String FixBody?
        // FixBody ::= INDENT FixAction ( NEWLINE FixAction )* ( NEWLINE FixExample )* DEDENT
        //           | INDENT FixExample ( NEWLINE FixExample )* DEDENT
        /// <summary>
        /// The parser's errors in a fix's lines. The order of its actions and examples is the
        /// Binder's to check.
        /// </summary>
        private void FixErrors(Node node)
        {
            if (HeaderError(node) != null)
            {
                return;
            }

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
                    exampleFailed = inner.Kind != Kind.FixExample || inner.ErrorAtEnd() != null;
                    continue;
                }

                if (inner.Kind != Kind.FixAction && ErrorOf(at) is { } error && error.Span.Start == first.Span.Start)
                {
                    Reword(at, "a fix action ('add', 'remove', 'substitute', 'todo' or 'custom')");
                }
            }
        }
    }
}
