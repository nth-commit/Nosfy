using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;

namespace Rules.Compiler.Language
{
    /// <param name="RuleSet">Always a tree, with missing tokens and error nodes where the text is broken.</param>
    public sealed record ParseResult(RuleSetSyntax RuleSet, ImmutableArray<RulesDiagnostic> Diagnostics)
    {
        public bool HasErrors => Diagnostics.Any(d => d.IsError);
    }

    /// <summary>
    /// Recursive-descent parser for grammar/rules.ebnf. Each method is named after
    /// the production it parses. It follows the error rules at the end of the grammar:
    /// it always returns a tree, and a line that doesn't parse costs that line only
    /// (see ParseBlockLines), so one mistake reports one error.
    /// </summary>
    public sealed class Parser
    {
        private static readonly Regex RuleIdPattern = new Regex("^[A-Z][A-Z0-9]*[0-9]$");

        private static readonly HashSet<string> SymbolKinds = new HashSet<string>
        {
            "namespace", "type", "class", "struct", "interface", "record", "enum", "delegate", "member",
            "method", "constructor", "property", "field", "event", "parameter", "typeparam", "local",
        };

        private static readonly HashSet<string> Modifiers = new HashSet<string>
        {
            "public", "internal", "protected", "private", "static", "abstract", "sealed", "virtual",
            "override", "async", "readonly", "partial", "const",
        };

        private static readonly HashSet<string> PrimaryKeywords = new HashSet<string>
        {
            "not", "is", "derives", "implements", "returns", "parameters", "nested", "assembly",
            "attribute", "modifier", "prefix", "suffix", "case", "word", "file", "either", "neither",
            "custom", "any",
        };

        private static readonly HashSet<string> LocateKeywords = new HashSet<string> { "in", "to" };

        private static readonly HashSet<string> SettingKeywords = new HashSet<string>
        {
            "severity", "category", "message", "because", "help",
        };

        private static readonly HashSet<string> EffectKeywords = new HashSet<string> { "forbid", "require", "restrict" };

        private readonly ImmutableArray<Token> _tokens;
        private readonly List<RulesDiagnostic> _diagnostics;
        private int _pos;

        /// <summary>Indents minus dedents consumed so far; 0 between top-level items.</summary>
        private int _depth;

        /// <summary>Syntax errors met so far, reported here or already by the lexer.</summary>
        private int _failures;

        private Parser(ImmutableArray<Token> tokens, List<RulesDiagnostic> diagnostics)
        {
            _tokens = tokens;
            _diagnostics = diagnostics;
        }

        public static ParseResult Parse(string text)
        {
            var diagnostics = new List<RulesDiagnostic>();
            var tokens = Lexer.Lex(text, diagnostics);
            var lexical = diagnostics.Count;
            var parser = new Parser(tokens, diagnostics);
            var ruleSet = parser.ParseFile();

            // One error per mistake: a line the lexer couldn't read gets no parser errors as well.
            var badLines = new HashSet<int>(diagnostics.Take(lexical).Select(d => LineStart(text, d.Span.Start)));
            var kept = diagnostics.Where((d, i) => i < lexical || !badLines.Contains(LineStart(text, d.Span.Start)));
            return new ParseResult(ruleSet, kept.OrderBy(d => d.Span.Start).ToImmutableArray());
        }

        private static int LineStart(string text, int offset) =>
            offset == 0 ? 0 : text.LastIndexOf('\n', Math.Min(offset, text.Length) - 1) + 1;

        // ------------------------------------------------------------ helpers

        /// <summary>
        /// A syntax error that abandons the current line. Diagnostic is null when the
        /// lexer has already reported the problem (a Bad token).
        /// </summary>
        private sealed class ParseException : Exception
        {
            public ParseException(RulesDiagnostic? diagnostic) => Diagnostic = diagnostic;

            public RulesDiagnostic? Diagnostic { get; }
        }

        private Token Current => _tokens[_pos];

        private Token PeekToken(int offset) => _tokens[Math.Min(_pos + offset, _tokens.Length - 1)];

        private int StartOf => Current.Span.Start;

        private static bool IsLayout(Token token) =>
            token.Kind is TokenKind.Newline or TokenKind.Indent or TokenKind.Dedent or TokenKind.EndOfFile;

        /// <summary>From <paramref name="start"/> to the end of the last token consumed, layout tokens aside.</summary>
        private TextSpan SpanFrom(int start) => TextSpan.FromBounds(start, Math.Max(start, EndOfPrevious));

        /// <summary>The end of the last token consumed, layout tokens aside: where a missing token is reported.</summary>
        private int EndOfPrevious
        {
            get
            {
                for (var i = _pos - 1; i >= 0; i--)
                {
                    if (!IsLayout(_tokens[i]))
                    {
                        return _tokens[i].Span.End;
                    }
                }

                return 0;
            }
        }

        private Token Advance()
        {
            var token = _tokens[_pos++];
            if (token.Kind == TokenKind.Indent)
            {
                _depth++;
            }
            else if (token.Kind == TokenKind.Dedent)
            {
                _depth--;
            }

            return token;
        }

        private RulesDiagnostic SyntaxError(TextSpan span, string message) =>
            new RulesDiagnostic(RulesDiagnostics.SyntaxError, span, message);

        /// <summary>An error that abandons the current line.</summary>
        private ParseException Error(TextSpan span, string message) => new ParseException(SyntaxError(span, message));

        /// <summary>An error that doesn't stop parsing: the line is understood, but misplaced or malformed.</summary>
        private void Report(TextSpan span, string message)
        {
            _failures++;
            _diagnostics.Add(SyntaxError(span, message));
        }

        /// <summary>Errors about a line's place in its block, held until the line parses.</summary>
        private readonly List<(TextSpan Span, string Message)> _misplaced = new List<(TextSpan, string)>();

        /// <summary>
        /// Reports a line that parses but stands in the wrong place, once the whole line has
        /// parsed without error: a line that fails reports only its own error.
        /// </summary>
        private void Misplaced(TextSpan span, string message) => _misplaced.Add((span, message));

        /// <summary>Reports the misplaced-line errors held since <paramref name="mark"/>, or drops them if the line failed.</summary>
        private void SettleMisplaced(int mark, bool lineFailed)
        {
            if (!lineFailed)
            {
                for (var i = mark; i < _misplaced.Count; i++)
                {
                    Report(_misplaced[i].Span, _misplaced[i].Message);
                }
            }

            _misplaced.RemoveRange(mark, _misplaced.Count - mark);
        }

        /// <summary>
        /// The current token isn't <paramref name="expected"/>. At the end of a line the token
        /// is missing, and is reported just after the token before it. An indented line is
        /// reported at its first token. A Bad token is already reported by the lexer.
        /// </summary>
        private ParseException Unexpected(string expected)
        {
            if (At(TokenKind.Bad))
            {
                return new ParseException(null);
            }

            if (At(TokenKind.Indent) && expected != "the end of the line")
            {
                // The line ended before what was expected; the indented line after it isn't the mistake.
                return Error(new TextSpan(EndOfPrevious, 0), $"Expected {expected}, found the end of the line");
            }

            // An indented line where none belongs is reported on its first token.
            var span = At(TokenKind.Indent) ? PeekToken(1).Span
                : IsLayout(Current) ? new TextSpan(EndOfPrevious, 0)
                : Current.Span;
            return Error(span, $"Expected {expected}, found {Current.Describe()}");
        }

        private bool At(TokenKind kind) => Current.Kind == kind;

        private bool AtKeyword(string keyword) => Current.IsKeyword(keyword);

        private bool AtPunctuation(string punctuation) => Current.IsPunctuation(punctuation);

        private bool TryKeyword(string keyword)
        {
            if (!AtKeyword(keyword))
            {
                return false;
            }

            Advance();
            return true;
        }

        private bool TryPunctuation(string punctuation)
        {
            if (!AtPunctuation(punctuation))
            {
                return false;
            }

            Advance();
            return true;
        }

        private Token ExpectKeyword(string keyword) =>
            AtKeyword(keyword) ? Advance() : throw Unexpected($"'{keyword}'");

        private Token ExpectPunctuation(string punctuation) =>
            AtPunctuation(punctuation) ? Advance() : throw Unexpected($"'{punctuation}'");

        private Token Expect(TokenKind kind, string description) =>
            At(kind) ? Advance() : throw Unexpected(description);

        private Token? Optional(TokenKind kind) => At(kind) ? Advance() : null;

        /// <summary>
        /// A part of a header line (a rule's ID, a selector's name). When it's missing, reports
        /// that once per header and returns an empty token in its place, so the item keeps
        /// its other parts and its body.
        /// </summary>
        private Token HeaderPart(TokenKind kind, string description, ref bool failed)
        {
            if (At(kind))
            {
                return Advance();
            }

            if (!failed)
            {
                Record(Unexpected(description), _pos);
            }

            failed = true;
            return new Token(kind, "", new TextSpan(EndOfPrevious, 0));
        }

        /// <summary>
        /// Ends a header line: anything after its parts is reported (once per header) and
        /// skipped, up to the block indented under it.
        /// </summary>
        private void EndHeader(string expected, ref bool failed)
        {
            if (At(TokenKind.Indent) || At(TokenKind.Newline) || At(TokenKind.Dedent) || At(TokenKind.EndOfFile))
            {
                return;
            }

            var lineStart = _pos;
            var error = Unexpected(expected);
            SkipRestOfLine(_depth, stopAtIndent: true);
            if (!failed)
            {
                Record(error, lineStart);
            }

            failed = true;
        }

        /// <summary>Counts a failed line, and reports it unless the lexer already reported a Bad token on it.</summary>
        private void Record(ParseException error, int lineStart)
        {
            _failures++;
            for (var i = lineStart; i < _pos; i++)
            {
                if (_tokens[i].Kind == TokenKind.Bad)
                {
                    return;
                }
            }

            if (error.Diagnostic is { } diagnostic)
            {
                _diagnostics.Add(diagnostic);
            }
        }

        /// <summary>
        /// Skips to the end of the current line of the block at <paramref name="depth"/>,
        /// past the lines indented under it, or up to them when <paramref name="stopAtIndent"/>.
        /// </summary>
        private void SkipRestOfLine(int depth, bool stopAtIndent)
        {
            while (!At(TokenKind.EndOfFile) && _depth >= depth)
            {
                if (_depth == depth && (At(TokenKind.Newline) || At(TokenKind.Dedent) || (stopAtIndent && At(TokenKind.Indent))))
                {
                    return;
                }

                Advance();
            }
        }

        /// <summary>
        /// Parses the lines of an indented block, one call to <paramref name="line"/> each, up to
        /// and including the block's Dedent. A line that fails is reported and skipped, with the
        /// lines indented under it, and <paramref name="onError"/> gets its span to keep an error node.
        /// </summary>
        private void ParseBlockLines(Action line, Action<TextSpan>? onError = null)
        {
            Expect(TokenKind.Indent, "an indented line");
            var depth = _depth;
            while (true)
            {
                var lineStart = _pos;
                var start = StartOf;
                var failures = _failures;
                var misplaced = _misplaced.Count;
                try
                {
                    line();
                    if (!At(TokenKind.Newline) && !At(TokenKind.Dedent) && !At(TokenKind.EndOfFile))
                    {
                        throw Unexpected("the end of the line");
                    }

                    SettleMisplaced(misplaced, lineFailed: _failures != failures);
                }
                catch (ParseException e)
                {
                    SettleMisplaced(misplaced, lineFailed: true);
                    SkipRestOfLine(depth, stopAtIndent: false);
                    Record(e, lineStart);
                    onError?.Invoke(SpanFrom(start));
                }

                if (At(TokenKind.Newline) && _depth == depth)
                {
                    Advance();
                }
                else
                {
                    if (At(TokenKind.Dedent))
                    {
                        Advance();
                    }

                    return;
                }
            }
        }

        // ------------------------------------------------------------ file

        // File ::= ( Header ( NEWLINE FileBody )? | FileBody )?
        // FileBody ::= Using ( NEWLINE Using )* ( NEWLINE Item )* | Item ( NEWLINE Item )*
        private RuleSetSyntax ParseFile()
        {
            var start = StartOf;
            var failed = false;

            // Header ::= 'namespace' QualifiedName ( 'version' Integer )? | 'version' Integer
            // Without a namespace, the rule set takes the project's RootNamespace (see Binder).
            QualifiedNameSyntax? name = null;
            Token? version = null;
            if (AtKeyword("namespace") || AtKeyword("version"))
            {
                if (TryKeyword("namespace"))
                {
                    var nameStart = StartOf;
                    var parts = ImmutableArray.CreateBuilder<Token>();
                    parts.Add(HeaderPart(TokenKind.Identifier, "the rule set's namespace", ref failed));
                    while (!failed && TryPunctuation("."))
                    {
                        parts.Add(HeaderPart(TokenKind.Identifier, "a name", ref failed));
                    }

                    name = new QualifiedNameSyntax(parts.ToImmutable(), SpanFrom(nameStart));
                }

                if (TryKeyword("version"))
                {
                    version = HeaderPart(TokenKind.Integer, "a version number", ref failed);
                }

                EndHeader("the end of the line", ref failed);
                if (At(TokenKind.Indent))
                {
                    // Nothing is indented under the header.
                    var lineStart = _pos;
                    var error = Unexpected("the end of the line");
                    SkipRestOfLine(0, stopAtIndent: false);
                    Record(error, lineStart);
                }
            }
            else
            {
                // A first line that is neither a header nor the start of an item is reported with
                // everything a first line may be, then skipped.
                while (At(TokenKind.Newline))
                {
                    Advance();
                }

                if (!At(TokenKind.EndOfFile) && !(AtKeyword("using") || AtKeyword("rule") || AtKeyword("selector") || AtKeyword("prelude") || AtKeyword("target")))
                {
                    var lineStart = _pos;
                    var error = Unexpected("'namespace', 'using', 'rule', 'selector', 'prelude' or 'target'");
                    SkipRestOfLine(0, stopAtIndent: false);
                    Record(error, lineStart);
                }
            }

            var usings = ImmutableArray.CreateBuilder<UsingSyntax>();
            var items = ImmutableArray.CreateBuilder<ItemSyntax>();
            while (!At(TokenKind.EndOfFile))
            {
                if (At(TokenKind.Newline))
                {
                    Advance();
                    continue;
                }

                var itemStart = _pos;
                try
                {
                    if (AtKeyword("using"))
                    {
                        var keyword = Current.Span;
                        usings.Add(ParseUsing());
                        if (items.Count > 0)
                        {
                            Report(keyword, "'using' directives must come before other items");
                        }
                    }
                    else
                    {
                        items.Add(ParseItem());
                    }

                    if (!At(TokenKind.Newline) && !At(TokenKind.EndOfFile))
                    {
                        throw Unexpected("the end of the line");
                    }
                }
                catch (ParseException e)
                {
                    Recover(itemStart);
                    Record(e, itemStart);
                }
            }

            return new RuleSetSyntax(name, version, usings.ToImmutable(), items.ToImmutable(), SpanFrom(start));
        }

        /// <summary>Skip to the line after the broken item: the next Newline outside every indented block.</summary>
        private void Recover(int itemStart)
        {
            if (_pos == itemStart && !At(TokenKind.EndOfFile))
            {
                Advance();
            }

            while (!At(TokenKind.EndOfFile) && !(At(TokenKind.Newline) && _depth == 0))
            {
                Advance();
            }

            _depth = 0;
        }

        // QualifiedName ::= Identifier ( '.' Identifier )*
        private QualifiedNameSyntax ParseQualifiedName()
        {
            var start = StartOf;
            var parts = ImmutableArray.CreateBuilder<Token>();
            parts.Add(Expect(TokenKind.Identifier, "a name"));
            while (TryPunctuation("."))
            {
                parts.Add(Expect(TokenKind.Identifier, "a name"));
            }

            return new QualifiedNameSyntax(parts.ToImmutable(), SpanFrom(start));
        }

        // Using ::= 'using' ( Identifier '=' )? QualifiedName
        private UsingSyntax ParseUsing()
        {
            var start = StartOf;
            ExpectKeyword("using");
            Token? alias = null;
            if (At(TokenKind.Identifier) && PeekToken(1).IsPunctuation("="))
            {
                alias = Advance();
                Advance();
            }

            return new UsingSyntax(alias, ParseQualifiedName(), SpanFrom(start));
        }

        // Item ::= Selector | Prelude | Target | Rule
        private ItemSyntax ParseItem()
        {
            var start = StartOf;
            if (TryKeyword("selector"))
            {
                // Selector ::= 'selector' Identifier ( Line SelectorBlock? | SelectorBlock )
                var failed = false;
                var name = HeaderPart(TokenKind.Identifier, "a selector name", ref failed);
                if (failed)
                {
                    SkipRestOfLine(_depth, stopAtIndent: true);
                }

                var examples = ImmutableArray.CreateBuilder<ExampleSyntax>();
                var condition = ParseBody(examples, headerFailed: failed);
                return new SelectorSyntax(name, condition, examples.ToImmutable(), SpanFrom(start));
            }

            if (TryKeyword("prelude"))
            {
                // Prelude ::= 'prelude' String? CodeBlock
                var assembly = Optional(TokenKind.String);
                var code = Expect(TokenKind.CodeBlock, "a code block");
                return new PreludeSyntax(assembly, code, SpanFrom(start));
            }

            if (TryKeyword("target"))
            {
                // Target ::= 'target' String
                return new TargetSyntax(Expect(TokenKind.String, "a target framework"), SpanFrom(start));
            }

            if (AtKeyword("rule"))
            {
                return ParseRule();
            }

            throw Unexpected("'rule', 'selector', 'prelude' or 'target'");
        }

        // ------------------------------------------------------------ rules

        // Rule ::= 'rule' RuleId String
        //          INDENT ( Setting NEWLINE )* ( RuleBody | RuleCase ( NEWLINE RuleCase )+ ) DEDENT
        private RuleSyntax ParseRule()
        {
            var start = StartOf;
            var failuresBefore = _failures;
            ExpectKeyword("rule");
            var failed = false;
            var id = HeaderPart(TokenKind.Identifier, "a rule ID", ref failed);
            if (!failed && !RuleIdPattern.IsMatch(id.Value))
            {
                Report(id.Span, $"Rule ID '{id.Value}' must be upper-case letters and digits, ending in a digit (e.g. ARCH001)");
                failed = true;
            }

            var title = HeaderPart(TokenKind.String, "a rule title", ref failed);
            EndHeader("the end of the line", ref failed);

            var settings = ImmutableArray.CreateBuilder<SettingSyntax>();
            var body = new BodyBuilder("A rule");
            var cases = ImmutableArray.CreateBuilder<CaseSyntax>();
            if (!At(TokenKind.Indent))
            {
                if (!failed)
                {
                    Record(Unexpected("the rule's settings and effect, indented on the lines below"), _pos);
                }
            }
            else
            {
                ParseBlockLines(() =>
                {
                    if (Current.Kind == TokenKind.Keyword && SettingKeywords.Contains(Current.Value))
                    {
                        var keyword = Current.Span;
                        settings.Add(ParseSetting());
                        if (body.Started || cases.Count > 0)
                        {
                            Misplaced(keyword, cases.Count > 0 ? "Settings come before the cases" : "Settings come before the effect");
                        }
                    }
                    else if (AtKeyword("case"))
                    {
                        if (body.Started)
                        {
                            throw Error(Current.Span, "A rule has one effect or two or more cases, not both");
                        }

                        cases.Add(ParseCase());
                    }
                    else if (cases.Count > 0)
                    {
                        throw Error(Current.Span, "In a rule with cases, effects, fixes and examples go inside a case");
                    }
                    else if (!TryParseBodyLine(body))
                    {
                        throw Unexpected("a setting, an effect ('forbid', 'require' or 'restrict'), 'case', 'fix' or an example");
                    }
                });
            }

            // Errors about the rule as a whole would repeat an error already reported inside it.
            if (cases.Count == 1 && _failures == failuresBefore)
            {
                Report(cases[0].Keyword.Span, "A rule with cases needs two or more; move this case's lines into the rule");
            }

            // A rule whose lines failed has already reported why; saying it has no effect would be a second error.
            if (cases.Count == 0 && body.Effect == null && _failures == failuresBefore)
            {
                Report(id.Span, $"Rule {id.Value} has no effect; add a 'forbid', 'require' or 'restrict' line");
            }

            var end = SpanFrom(start).End;
            RuleContentSyntax content = cases.Count == 0
                ? body.Build(end)
                : new RuleCasesSyntax(cases.ToImmutable(), TextSpan.FromBounds(cases[0].Span.Start, end));
            return new RuleSyntax(id, title, settings.ToImmutable(), content, SpanFrom(start));
        }

        /// <summary>The lines of a RuleBody as they are parsed.</summary>
        private sealed class BodyBuilder
        {
            public BodyBuilder(string owner) => Owner = owner;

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
        /// <summary>
        /// Parses one line of a RuleBody; false when the line starts none of its parts.
        /// A part out of order is reported and kept.
        /// </summary>
        private bool TryParseBodyLine(BodyBuilder body)
        {
            var lineStart = StartOf;
            if (Current.Kind == TokenKind.Keyword && EffectKeywords.Contains(Current.Value))
            {
                body.Start = body.Started ? body.Start : lineStart;
                var keyword = Current.Span;
                var effect = ParseEffect();
                if (body.Effect != null)
                {
                    Misplaced(keyword, body.Owner == "A rule"
                        ? "A rule has one effect; for several checks under one ID, use 'case' blocks"
                        : "A case has one effect");
                }
                else
                {
                    body.Effect = effect;
                }

                return true;
            }

            if (AtKeyword("fix"))
            {
                body.Start = body.Started ? body.Start : lineStart;
                var keyword = Current.Span;
                var misplaced = body.Effect == null;
                body.Fixes.Add(ParseFix());
                if (misplaced)
                {
                    Misplaced(keyword, "Fixes come after the effect and its examples");
                }

                return true;
            }

            if (AtKeyword("example") || AtKeyword("nonexample"))
            {
                body.Start = body.Started ? body.Start : lineStart;
                var keyword = Current.Span;
                var afterFix = body.Fixes.Count > 0;
                body.Examples.Add(ParseExample());
                if (body.Effect == null)
                {
                    Misplaced(keyword, "Examples come after the effect");
                }
                else if (afterFix)
                {
                    Misplaced(keyword, $"{body.Owner}'s examples come before its fixes; an example of a fix goes inside the fix, with a 'becomes' block");
                }

                return true;
            }

            return false;
        }

        // RuleCase ::= 'case' INDENT ( 'message' String NEWLINE )? RuleBody DEDENT
        private CaseSyntax ParseCase()
        {
            var start = StartOf;
            var keyword = ExpectKeyword("case");
            var failuresBefore = _failures;
            var failed = false;
            EndHeader("the end of the line", ref failed);

            SettingSyntax? message = null;
            var body = new BodyBuilder("A case");
            if (!At(TokenKind.Indent))
            {
                if (!failed)
                {
                    Record(Unexpected("the case's effect, indented on the lines below"), _pos);
                }
            }
            else
            {
                ParseBlockLines(() =>
                {
                    if (Current.Kind == TokenKind.Keyword && SettingKeywords.Contains(Current.Value))
                    {
                        if (Current.Value != "message")
                        {
                            throw Error(Current.Span, $"A case may set only 'message'; '{Current.Value}' belongs to the rule");
                        }

                        var keyword = Current.Span;
                        var misplaced = message != null || body.Started;
                        var setting = ParseSetting();
                        message ??= setting;
                        if (misplaced)
                        {
                            Misplaced(keyword, "A case's 'message' comes once, before its effect");
                        }
                    }
                    else if (!TryParseBodyLine(body))
                    {
                        throw Unexpected("an effect ('forbid', 'require' or 'restrict'), 'fix' or an example");
                    }
                });
            }

            if (body.Effect == null && _failures == failuresBefore)
            {
                Report(keyword.Span, "This case has no effect; add a 'forbid', 'require' or 'restrict' line");
            }

            return new CaseSyntax(keyword, message, body.Build(SpanFrom(start).End), SpanFrom(start));
        }

        // Setting ::= 'severity' Severity | 'category' String | 'message' String | 'because' String | 'help' String
        private SettingSyntax ParseSetting()
        {
            var start = StartOf;
            var keyword = Advance();
            if (keyword.Value == "severity")
            {
                if (Current.Kind == TokenKind.Keyword &&
                    (Current.Value == "error" || Current.Value == "warning" || Current.Value == "info" || Current.Value == "hidden"))
                {
                    return new SettingSyntax(keyword, Advance(), SpanFrom(start));
                }

                throw Unexpected("error, warning, info or hidden");
            }

            return new SettingSyntax(keyword, Expect(TokenKind.String, "a string"), SpanFrom(start));
        }

        // Effect ::= ( 'forbid' | 'require' | 'restrict' ) Body
        private EffectSyntax ParseEffect()
        {
            var start = StartOf;
            var verb = Advance();
            var condition = ParseBody(examples: null);
            return new EffectSyntax(verb, condition, SpanFrom(start));
        }

        // ------------------------------------------------------------ conditions

        /// <summary>
        /// Body ::= Line Block? | Block, and for a selector, Line SelectorBlock? | SelectorBlock.
        /// The lines are joined by AND; an `in`, `at` or `to` takes the rest of the body.
        /// A line that fails becomes an ErrorConditionSyntax.
        /// </summary>
        /// <param name="examples">Where a selector's examples go; null where examples aren't allowed.</param>
        /// <param name="headerFailed">The line holding the body already reported an error; don't report a missing first line.</param>
        private ConditionSyntax ParseBody(ImmutableArray<ExampleSyntax>.Builder? examples, bool headerFailed = false)
        {
            var start = StartOf;
            var depth = _depth;
            var failures = _failures;
            var segments = new List<object>();
            if (!At(TokenKind.Indent))
            {
                if (headerFailed && IsLayout(Current))
                {
                    segments.Add((ConditionSyntax)new ErrorConditionSyntax(new TextSpan(EndOfPrevious, 0)));
                }
                else
                {
                    var lineStart = _pos;
                    var misplaced = _misplaced.Count;
                    try
                    {
                        ParseLine(segments);
                        if (!At(TokenKind.Indent) && !At(TokenKind.Newline) && !At(TokenKind.Dedent) && !At(TokenKind.EndOfFile))
                        {
                            throw Unexpected("the end of the line");
                        }

                        SettleMisplaced(misplaced, lineFailed: false);
                    }
                    catch (ParseException e)
                    {
                        SettleMisplaced(misplaced, lineFailed: true);
                        SkipRestOfLine(depth, stopAtIndent: true);
                        Record(e, lineStart);
                        segments.Clear();
                        segments.Add((ConditionSyntax)new ErrorConditionSyntax(SpanFrom(start)));
                    }
                }
            }

            if (At(TokenKind.Indent))
            {
                var mark = 0;
                var conditionLine = false;
                ParseBlockLines(
                    () =>
                    {
                        mark = segments.Count;
                        conditionLine = false;
                        if (examples != null && (AtKeyword("example") || AtKeyword("nonexample")))
                        {
                            examples.Add(ParseExample());
                            return;
                        }

                        var lineSpan = Current.Span;
                        conditionLine = true;
                        ParseLine(segments);
                        if (examples != null && examples.Count > 0)
                        {
                            Misplaced(lineSpan, "A selector's conditions come before its examples");
                        }
                    },
                    span =>
                    {
                        segments.RemoveRange(mark, segments.Count - mark);
                        if (conditionLine)
                        {
                            segments.Add((ConditionSyntax)new ErrorConditionSyntax(span));
                        }
                    });
            }

            if (segments.Count == 0)
            {
                if (_failures == failures)
                {
                    Report(new TextSpan(start, 0), "Expected at least one condition before the examples");
                }

                segments.Add((ConditionSyntax)new ErrorConditionSyntax(new TextSpan(start, 0)));
            }

            return Build(segments, 0);
        }

        /// <summary>
        /// Line ::= OrExpr Locate? | Locate. Adds the line to <paramref name="segments"/>:
        /// conditions, and the `in` and `to` keywords between them.
        /// </summary>
        private void ParseLine(List<object> segments)
        {
            SkipAt();
            if (!IsLocate(Current))
            {
                segments.Add(ParseOr());
            }

            while (IsLocate(Current) || AtKeyword("at"))
            {
                if (SkipAt())
                {
                    // What followed `at` joins the line's conditions.
                    segments.Add(ParseOr());
                    continue;
                }

                segments.Add(Advance());
                segments.Add(ParseOr());
            }
        }

        /// <summary>
        /// `at` was dropped from the language: on an attribute, modifier, name or file, the
        /// effect's other conditions test the declaration it is on. Reports an `at` once its line
        /// parses, and reads on as if it weren't there.
        /// </summary>
        private bool SkipAt()
        {
            if (!AtKeyword("at"))
            {
                return false;
            }

            Misplaced(Current.Span, "Leave out 'at': an effect's conditions on an attribute, modifier, name or file already test the declaration it's on");
            Advance();
            return true;
        }

        private static bool IsLocate(Token token) => token.Kind == TokenKind.Keyword && LocateKeywords.Contains(token.Value);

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
        private ConditionSyntax ParseOr()
        {
            var start = StartOf;
            var first = ParseTerm();
            if (!AtKeyword("or"))
            {
                return first;
            }

            var operands = ImmutableArray.CreateBuilder<ConditionSyntax>();
            operands.Add(first);
            while (TryKeyword("or"))
            {
                operands.Add(ParseTerm());
            }

            return new EitherConditionSyntax(operands.ToImmutable(), SpanFrom(start));
        }

        // Term ::= Factor+
        private ConditionSyntax ParseTerm()
        {
            var start = StartOf;
            if (!StartsFactor(Current))
            {
                throw Unexpected("a condition");
            }

            var operands = ImmutableArray.CreateBuilder<ConditionSyntax>();
            while (StartsFactor(Current))
            {
                operands.Add(ParseFactor());
            }

            return operands.Count == 1 ? operands[0] : new AllConditionSyntax(operands.ToImmutable(), SpanFrom(start));
        }

        private static bool StartsFactor(Token token) =>
            token.IsPunctuation("(")
            || token.IsPunctuation("*")
            || token.IsPunctuation("**")
            || token.Kind == TokenKind.Identifier
            || token.Kind == TokenKind.Keyword
               && (SymbolKinds.Contains(token.Value) || Modifiers.Contains(token.Value) || PrimaryKeywords.Contains(token.Value));

        // Factor ::= 'not' Factor | Primary
        private ConditionSyntax ParseFactor()
        {
            var start = StartOf;
            if (TryKeyword("not"))
            {
                return new NotConditionSyntax(ParseFactor(), SpanFrom(start));
            }

            return ParsePrimary();
        }

        private ConditionSyntax ParsePrimary()
        {
            var start = StartOf;

            if (TryPunctuation("("))
            {
                var segments = new List<object>();
                ParseLine(segments);
                ExpectPunctuation(")");
                return Build(segments, 0);
            }

            if (AtPunctuation("*") || AtPunctuation("**"))
            {
                return ParsePatternCondition();
            }

            if (At(TokenKind.Identifier))
            {
                var next = PeekToken(1);
                if (next.IsPunctuation("."))
                {
                    return ParsePatternCondition();
                }

                if (Keywords.CSharpTypes.Contains(Current.Value))
                {
                    return new IsConditionSyntax(ParseTypeRef(), SpanFrom(start));
                }

                if (next.IsPunctuation("<"))
                {
                    throw Error(Current.Span, $"'{Current.Value}' is not qualified; write its full name, or 'is {Current.Value}<…>'");
                }

                return new SelectorReferenceSyntax(Advance(), SpanFrom(start));
            }

            if (!At(TokenKind.Keyword))
            {
                throw Unexpected("a condition");
            }

            var keyword = Current.Value;

            if (keyword == "local")
            {
                Advance();
                return new KeywordConditionSyntax(TryKeyword("function") ? "local function" : "local", SpanFrom(start));
            }

            if (SymbolKinds.Contains(keyword) || Modifiers.Contains(keyword) || keyword == "nested" || keyword == "any")
            {
                Advance();
                return new KeywordConditionSyntax(keyword, SpanFrom(start));
            }

            var token = Advance();
            switch (keyword)
            {
                case "is":
                    return new IsConditionSyntax(ParseTypeRef(), SpanFrom(start));

                case "derives":
                case "implements":
                case "returns":
                    return new RelationConditionSyntax(token, ParseFactor(), SpanFrom(start));

                case "parameters":
                    var contains = TryKeyword("contains");
                    return new ParametersConditionSyntax(contains, ParseParameterList(), SpanFrom(start));

                case "assembly":
                    return new AssemblyConditionSyntax(ParsePattern(), SpanFrom(start));

                case "attribute":
                    return new AttributeConditionSyntax(ParseTypeRef(), SpanFrom(start));

                case "modifier":
                    return new ModifierConditionSyntax(ExpectModifier(), SpanFrom(start));

                case "prefix":
                case "suffix":
                case "word":
                    return new NameTestSyntax(token, ParseStringSet(), SpanFrom(start));

                case "case":
                    if (Current.Kind == TokenKind.Keyword &&
                        (Current.Value == "pascal" || Current.Value == "camel" || Current.Value == "upper_snake" || Current.Value == "lower_snake"))
                    {
                        return new NameTestSyntax(token, ImmutableArray.Create(Advance()), SpanFrom(start));
                    }

                    throw Unexpected("pascal, camel, upper_snake or lower_snake");

                case "file":
                    return new FileConditionSyntax(Expect(TokenKind.String, "a file name glob"), SpanFrom(start));

                case "either":
                case "neither":
                    // 'either' Block | 'neither' Block: one alternative per line.
                    if (!At(TokenKind.Indent))
                    {
                        throw Unexpected($"the conditions of '{keyword}', one per line, indented on the lines below");
                    }

                    var operands = ImmutableArray.CreateBuilder<ConditionSyntax>();
                    var mark = 0;
                    ParseBlockLines(
                        () =>
                        {
                            mark = operands.Count;
                            var segments = new List<object>();
                            ParseLine(segments);
                            operands.Add(Build(segments, 0));
                        },
                        span =>
                        {
                            operands.RemoveRange(mark, operands.Count - mark);
                            operands.Add(new ErrorConditionSyntax(span));
                        });

                    return keyword == "either"
                        ? new EitherConditionSyntax(operands.ToImmutable(), SpanFrom(start))
                        : new NeitherConditionSyntax(operands.ToImmutable(), SpanFrom(start));

                case "custom":
                    return new CustomConditionSyntax(Expect(TokenKind.Identifier, "a method name"), SpanFrom(start));
            }

            throw Error(token.Span, $"Expected a condition, found {token.Describe()}");
        }

        private ConditionSyntax ParsePatternCondition()
        {
            var start = StartOf;
            var pattern = ParsePattern();
            if (pattern.Parts.Length < 2)
            {
                throw Error(pattern.Span, $"'{pattern}' needs a dotted name, as in '**.Main'; use 'any' to match every symbol");
            }

            return new PatternConditionSyntax(pattern, SpanFrom(start));
        }

        // Pattern ::= PatternPart ( '.' PatternPart )+, and AssemblyName ::= PatternPart ( '.' PatternPart )*
        private PatternSyntax ParsePattern()
        {
            var start = StartOf;
            var parts = ImmutableArray.CreateBuilder<PatternPartSyntax>();
            do
            {
                // PatternPart ::= NamePart | '*' | '**'
                var partStart = StartOf;
                if (AtPunctuation("*") || AtPunctuation("**"))
                {
                    parts.Add(new PatternPartSyntax(null, Advance(), SpanFrom(partStart)));
                }
                else
                {
                    parts.Add(new PatternPartSyntax(ParseNamePart(), null, SpanFrom(partStart)));
                }
            }
            while (TryPunctuation("."));

            return new PatternSyntax(parts.ToImmutable(), SpanFrom(start));
        }

        // StringSet ::= String | '(' String ( 'or' String )* ')'
        private ImmutableArray<Token> ParseStringSet()
        {
            if (At(TokenKind.String))
            {
                return ImmutableArray.Create(Advance());
            }

            ExpectPunctuation("(");
            var values = ImmutableArray.CreateBuilder<Token>();
            values.Add(Expect(TokenKind.String, "a string"));
            while (TryKeyword("or"))
            {
                values.Add(Expect(TokenKind.String, "a string"));
            }

            ExpectPunctuation(")");
            return values.ToImmutable();
        }

        // ParameterList ::= '(' ( TypeRef ( ',' TypeRef )* )? ')'
        private ImmutableArray<TypeRefSyntax> ParseParameterList()
        {
            ExpectPunctuation("(");
            var parameters = ImmutableArray.CreateBuilder<TypeRefSyntax>();
            if (!AtPunctuation(")"))
            {
                parameters.Add(ParseTypeRef());
                while (TryPunctuation(","))
                {
                    parameters.Add(ParseTypeRef());
                }
            }

            ExpectPunctuation(")");
            return parameters.ToImmutable();
        }

        // ------------------------------------------------------------ fixes

        // Fix ::= 'fix' String ( INDENT FixLine ( NEWLINE FixLine )* DEDENT )?
        // FixLine ::= FixAction | FixExample
        private FixSyntax ParseFix()
        {
            var start = StartOf;
            ExpectKeyword("fix");
            var title = Expect(TokenKind.String, "a fix title");
            ImmutableArray<FixActionSyntax>.Builder? actions = null;
            var examples = ImmutableArray.CreateBuilder<FixExampleSyntax>();
            if (At(TokenKind.Indent))
            {
                ParseBlockLines(() =>
                {
                    var keyword = Current.Span;
                    if (AtKeyword("nonexample"))
                    {
                        throw Error(keyword, "A fix's examples show what it writes, so a fix has no nonexamples; put the nonexample in the rule");
                    }

                    if (AtKeyword("example"))
                    {
                        examples.Add(ParseFixExample());
                        return;
                    }

                    // A line that isn't an example is an action, even when it fails, so the fix isn't derived.
                    actions ??= ImmutableArray.CreateBuilder<FixActionSyntax>();
                    var misplaced = examples.Count > 0;
                    actions.Add(ParseFixAction());
                    if (misplaced)
                    {
                        Misplaced(keyword, "A fix's actions come before its examples");
                    }
                });
            }

            return new FixSyntax(title, actions?.ToImmutable(), examples.ToImmutable(), SpanFrom(start));
        }

        private FixActionSyntax ParseFixAction()
        {
            var start = StartOf;

            if (TryKeyword("add"))
            {
                if (TryKeyword("attribute"))
                {
                    var template = ParseTemplate();
                    return new AddAttributeActionSyntax(template, ParseFixTarget(), SpanFrom(start));
                }

                var modifier = ExpectModifier("'attribute' or a modifier");
                return new AddModifierActionSyntax(modifier, ParseFixTarget(), SpanFrom(start));
            }

            if (TryKeyword("remove"))
            {
                if (TryKeyword("attribute"))
                {
                    var type = ParseTypeRef();
                    return new RemoveAttributeActionSyntax(type, ParseFixTarget(), SpanFrom(start));
                }

                if (TryKeyword("statement"))
                {
                    return new RemoveStatementActionSyntax(SpanFrom(start));
                }

                var modifier = ExpectModifier("'attribute', 'statement' or a modifier");
                return new RemoveModifierActionSyntax(modifier, ParseFixTarget(), SpanFrom(start));
            }

            if (TryKeyword("rename"))
            {
                ExpectKeyword("to");
                return new RenameActionSyntax(Expect(TokenKind.String, "a name"), SpanFrom(start));
            }

            if (TryKeyword("replace"))
            {
                ExpectKeyword("with");
                return new ReplaceActionSyntax(ParseTemplate(), SpanFrom(start));
            }

            if (TryKeyword("todo"))
            {
                var note = Expect(TokenKind.String, "a note");
                return new TodoActionSyntax(note, ParseFixTarget(), SpanFrom(start));
            }

            if (TryKeyword("custom"))
            {
                return new CustomActionSyntax(Expect(TokenKind.Identifier, "a method name"), SpanFrom(start));
            }

            throw Unexpected("a fix action ('add', 'remove', 'rename', 'replace', 'todo' or 'custom')");
        }

        private Token ExpectModifier(string expected = "a modifier") =>
            Current.Kind == TokenKind.Keyword && Modifiers.Contains(Current.Value) ? Advance() : throw Unexpected(expected);

        // Template ::= String | CodeBlock
        private Token ParseTemplate() =>
            At(TokenKind.String) || At(TokenKind.CodeBlock)
                ? Advance()
                : throw Unexpected("a string or code block template");

        // FixTarget ::= 'on' ( 'symbol' | 'site' | 'site' 'type' )
        private FixTarget ParseFixTarget()
        {
            if (!TryKeyword("on"))
            {
                return FixTarget.Default;
            }

            if (TryKeyword("symbol"))
            {
                return FixTarget.Symbol;
            }

            if (TryKeyword("site"))
            {
                return TryKeyword("type") ? FixTarget.SiteType : FixTarget.Site;
            }

            throw Unexpected("'symbol', 'site' or 'site type'");
        }

        // ------------------------------------------------------------ examples

        // FixExample ::= 'example' ( String? FileName? CodeBlock | Integer ) NEWLINE 'becomes' FileName? CodeBlock
        private FixExampleSyntax ParseFixExample()
        {
            var start = StartOf;
            ExpectKeyword("example");
            var reference = Optional(TokenKind.Integer);
            Token? label = null, path = null, before = null;
            if (reference == null)
            {
                label = Optional(TokenKind.String);
                path = ParseFileName();
                if (label == null && path == null && !At(TokenKind.CodeBlock))
                {
                    var missing = Unexpected("a code block, or the number of one of the rule's examples, as in 'example 1'");
                    if (!At(TokenKind.Newline) || !PeekToken(1).IsKeyword("becomes"))
                    {
                        throw missing;
                    }

                    // Report and read on, so the 'becomes' block below doesn't read as an action.
                    _failures++;
                    if (missing.Diagnostic is { } diagnostic)
                    {
                        _diagnostics.Add(diagnostic);
                    }
                }
                else
                {
                    before = Expect(TokenKind.CodeBlock, "a code block");
                }
            }

            if (!At(TokenKind.Newline) || !PeekToken(1).IsKeyword("becomes"))
            {
                throw Unexpected("'becomes' on the next line, at the same indentation as 'example', with the code once the fix has run");
            }

            Advance();
            Advance();
            var afterPath = ParseFileName();
            var after = Expect(TokenKind.CodeBlock, "a code block");
            return new FixExampleSyntax(reference, label, path, before, afterPath, after, SpanFrom(start));
        }

        // Example ::= 'example' String? FileName? CodeBlock | 'nonexample' String? FileName? CodeBlock
        private ExampleSyntax ParseExample()
        {
            var start = StartOf;
            var nonexample = AtKeyword("nonexample");
            Advance();
            var label = Optional(TokenKind.String);
            var path = ParseFileName();
            var code = Expect(TokenKind.CodeBlock, "a code block");
            var span = SpanFrom(start);
            if (At(TokenKind.Newline) && PeekToken(1).IsKeyword("becomes"))
            {
                // Keep the example, and skip its 'becomes' block so the next line parses.
                Advance();
                Report(Current.Span, "Only an example inside a 'fix' has a 'becomes' block; indent the example under the fix it shows");
                Advance();
                ParseFileName();
                Expect(TokenKind.CodeBlock, "a code block");
            }

            return nonexample
                ? new NonexampleSyntax(label, path, code, span)
                : new ViolationExampleSyntax(label, path, code, span);
        }

        // FileName ::= 'in' String
        private Token? ParseFileName() => TryKeyword("in") ? Expect(TokenKind.String, "a file path") : null;

        // ------------------------------------------------------------ type references

        // TypeRef ::= NamePart ( '.' NamePart )*
        private TypeRefSyntax ParseTypeRef()
        {
            var start = StartOf;
            var parts = ImmutableArray.CreateBuilder<NamePartSyntax>();
            parts.Add(ParseNamePart());
            while (TryPunctuation("."))
            {
                parts.Add(ParseNamePart());
            }

            return new TypeRefSyntax(parts.ToImmutable(), SpanFrom(start));
        }

        // NamePart ::= Identifier GenericSuffix?
        // GenericSuffix ::= '<' ','* '>' | '<' TypeRef ( ',' TypeRef )* '>'
        private NamePartSyntax ParseNamePart()
        {
            var start = StartOf;
            var name = Expect(TokenKind.Identifier, "a name");
            if (!TryPunctuation("<"))
            {
                return new NamePartSyntax(name, 0, ImmutableArray<TypeRefSyntax>.Empty, SpanFrom(start));
            }

            if (AtPunctuation(",") || AtPunctuation(">"))
            {
                var arity = 1;
                while (TryPunctuation(","))
                {
                    arity++;
                }

                ExpectPunctuation(">");
                return new NamePartSyntax(name, arity, ImmutableArray<TypeRefSyntax>.Empty, SpanFrom(start));
            }

            var arguments = ImmutableArray.CreateBuilder<TypeRefSyntax>();
            arguments.Add(ParseTypeRef());
            while (TryPunctuation(","))
            {
                arguments.Add(ParseTypeRef());
            }

            ExpectPunctuation(">");
            return new NamePartSyntax(name, 0, arguments.ToImmutable(), SpanFrom(start));
        }
    }
}
