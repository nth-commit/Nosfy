using System.Collections.Generic;
using System.Linq;
using MiniDsl;

namespace Nosfy.Compiler.Language
{
    /// <summary>
    /// The parser generated from nosfy.ebnf, which reads <see cref="NosfyLexer"/>'s tokens, with
    /// the hooks that put its errors in the language's words. <see cref="NosfyCompiler"/> binds
    /// the trees it makes.
    /// </summary>
    [GeneratedParser(typeof(NosfyLexer))]
    public static partial class NosfyGrammar
    {
        /// <summary>
        /// The words a syntax error uses for the token it found. Text is keyword or punctuation
        /// text; an identifier's name without '@'; a string's decoded content; an integer's
        /// digits; a code block's content with the fence indentation removed.
        /// </summary>
        private static partial string? FoundLabel(Token token) => token.Kind switch
        {
            TokenKind.EndOfFile => "the end of the file",
            TokenKind.Keyword => $"'{token.Text}'",
            TokenKind.Punctuation => $"'{token.Text}'",
            TokenKind.Identifier => $"identifier '{token.Text}'",
            TokenKind.String => token.Text.Length <= 30 ? $"string \"{token.Text}\"" : $"string \"{token.Text.Substring(0, 27)}...\"",
            TokenKind.Integer => $"number {token.Text}",
            TokenKind.CodeBlock => "code block",
            TokenKind.Newline => "the end of the line",
            TokenKind.Indent => "an indented line",
            TokenKind.Dedent => "the end of the line",
            TokenKind.Error => $"'{token.Text}'",
            _ => null,
        };

        /// <summary>
        /// The words a syntax error uses for what it expected: a kind of token, a production, or
        /// a place in the grammar. Null keeps the generator's words, which list the tokens.
        /// </summary>
        private static partial string? ExpectedLabel(Expectation at) => at switch
        {
            TokenKind.Identifier => "a name",
            TokenKind.String => "a string",
            TokenKind.Integer => "a number",
            TokenKind.CodeBlock => "a code block",

            Kind.Line or Kind.Conditions or Kind.ConditionBlock or Kind.ConditionLine or Kind.Factor or Kind.Primary or Kind.SelectorItem => "a condition",
            Kind.EffectLine => "'forbid', 'require', 'restrict', 'in', 'to' or 'when'",
            Kind.EffectBlock => "the effect and its 'in', 'to' or 'when', one per line, indented on the lines below",
            Kind.File => "'namespace', 'alias', 'rule', 'selector', 'prelude', 'target', 'package' or 'assembly'",
            Kind.Item => "'rule', 'selector', 'prelude', 'target', 'package' or 'assembly'",
            Kind.Setting => "a setting",
            Kind.Severity => "error, warning, info or hidden",
            Kind.FixAction => "a fix action ('add', 'remove', 'substitute', 'todo' or 'custom')",
            Kind.Template => "a string or code block template",
            Kind.Modifier => "a modifier",
            Kind.Case => "pascal, camel, upper_snake or lower_snake",
            Kind.PatternPart => "a name",

            Position.Header_QualifiedName => "the rule set's namespace",
            Position.Header_Version_Integer or Position.Header_Version_Integer2 => "a version number",
            Position.Alias_Identifier => "an alias name",
            Position.Alias_QualifiedName => "the full name of a namespace or type",
            Position.Selector_Identifier => "a selector name",
            Position.Selector_Choice => "a condition",
            Position.Target_String => "a target framework",
            Position.Package_Package_String => "a package ID, as in \"Microsoft.EntityFrameworkCore\"",
            Position.Package_String_String => "the package's version, as in \"8.0.0\"",
            Position.Assembly_String => "an assembly name, as in \"Contoso.Orders\"",
            Position.Assembly_Indent => "what the assembly provides, indented on the lines below, as in 'provides Contoso.Orders.**'",
            Position.Rule_Identifier => "a rule ID",
            Position.Rule_String => "a rule title",
            Position.Rule_Indent => "the rule's settings and effect, indented on the lines below",
            Position.RuleCase_Indent => "the case's effect, indented on the lines below",
            Position.Fix_String => "a fix title",
            Position.FixAction_String => "a note",
            Position.FixAction_Identifier => "a method name",
            Position.FixTarget_Choice => "'symbol', 'site' or 'site type'",
            Position.Primary_String => "a file name glob",
            Position.Primary_Either_Block => "the conditions of 'either', one per line, indented on the lines below",
            Position.Primary_Neither_Block => "the conditions of 'neither', one per line, indented on the lines below",
            Position.Primary_Custom_Identifier => "a method name",
            Position.FixExample_Choice => "a code block, or the number of one of the rule's examples, as in 'example 1'",
            Position.FixExample_Newline or Position.FixExample_Becomes => "'becomes' on the next line, at the same indentation as 'example', with the code once the fix has run",
            Position.FileName_String => "a file path",

            _ => null,
        };

        /// <summary>
        /// A rule's, a case's or a fix's lines out of order. The grammar gives their order, and the
        /// parser keeps such a line as a Misplaced node without reporting it: the Binder reads it
        /// where it stands and says where it belongs.
        /// </summary>
        static partial void ReportMisplaced(Kind within, Kind line, ref bool report) =>
            report = !IsRuleLine(within, line);

        /// <summary>Whether <paramref name="line"/> is a line of a rule, case or fix, read out of order in <paramref name="within"/>.</summary>
        internal static bool IsRuleLine(Kind within, Kind line) => within switch
        {
            Kind.Rule or Kind.RuleBody => line is Kind.Setting or Kind.RuleCase or Kind.Effect or Kind.Verb or Kind.Fix or Kind.Example,
            Kind.RuleCase => line is Kind.Setting or Kind.Effect or Kind.Verb or Kind.Fix or Kind.Example,
            Kind.FixBody => line is Kind.FixAction or Kind.FixExample,
            _ => false,
        };

        /// <summary>
        /// Whether <paramref name="error"/>, in <paramref name="node"/>, stands where a rule's or
        /// case's block ended before its effect or second case: in its block, at its end.
        /// </summary>
        internal static bool EndsBlock(Node node, Node error) =>
            node.Kind == Kind.RuleBody
            || (node.Kind is Kind.Rule or Kind.RuleCase && node.Children.TakeWhile(c => c != error).Any(c => c is Leaf { Terminal: "INDENT" }));

        /// <summary>
        /// Rewords the parser's errors where the grammar's words say less than the language's:
        /// a rule's, case's or fix's line that didn't parse, a <c>becomes</c> block outside a fix,
        /// a header or <c>alias</c> out of place, a <c>using</c>, a name that needs a dot, a type
        /// variable that isn't a type argument, and an <c>in</c>, <c>to</c> or <c>when</c> outside
        /// an <c>effect</c> block's lines. Drops the error
        /// where a rule's or case's block ended early, and where a fix's example failed before
        /// its <c>becomes</c> block: the Binder reports the first, and the example's error
        /// covers the second.
        /// </summary>
        static partial void Reword(Diagnostic error, ref Diagnostic? report)
        {
            if (error.Path.Count == 0)
            {
                return;
            }

            var parent = error.Path[error.Path.Count - 1];
            if (error.Node.Kind == Kind.Error && error.Node.Children.Count == 0 && EndsBlock(parent, error.Node))
            {
                report = null;
            }
            else if (error.At == Position.Pattern_Dot && DottedName(error, parent) is { } dotted)
            {
                report = dotted;
            }
            else if (RuleBlockOf(error) is { } within)
            {
                report = RuleLineError(error, within);
            }
            else if (FixLineOf(error) is var (fix, line))
            {
                report = FixLineError(error, fix, line);
            }
            else if (error.Node.Kind is Kind.Error or Kind.Misplaced && TreeReading.FirstLeaf(error.Node)?.Token is { } first)
            {
                report = OtherLineError(error, parent, first);
            }

            if (report is { Found: "'$'" } variable)
            {
                report = variable.With(variable.Span, $"{variable.Message}; a type variable such as '$T' stands for a type argument, as in 'IHandler<$T>'");
            }
            else if (report is { Found: "'in'" or "'to'" or "'when'" } clause && ClauseOutOfPlace(error))
            {
                report = clause.With(clause.Span, ClauseOutsideEffect(clause.Found));
            }
        }

        /// <summary>
        /// Whether a parser's error stands among a verb's or clause's conditions, outside
        /// parentheses, <c>either</c> and <c>neither</c>, where a clause keyword can't stand.
        /// </summary>
        private static bool ClauseOutOfPlace(Diagnostic error)
        {
            var conditions = -1;
            for (var i = 0; i < error.Path.Count; i++)
            {
                if (error.Path[i].Kind is Kind.Verb or Kind.Clause)
                {
                    conditions = i;
                }
            }

            return conditions >= 0 && !error.Path.Skip(conditions).Any(n => n.Kind is Kind.Block or Kind.Primary);
        }

        /// <summary>The error for a clause keyword, quoted as <paramref name="keyword"/>, outside an <c>effect</c> block's lines.</summary>
        private static string ClauseOutsideEffect(string keyword) =>
            $"{keyword} goes on a line of its own in an 'effect' block, after the 'forbid', 'require' or 'restrict'";

        private const string BecomesOutsideFix = "Only an example inside a 'fix' has a 'becomes' block; indent the example under the fix it shows";

        /// <summary>
        /// A name in a condition that needs a dot: a lone wildcard, or a generic name that isn't
        /// qualified. The grammar reads both as a pattern, and expects the dot after them.
        /// </summary>
        private static Diagnostic? DottedName(Diagnostic error, Node pattern)
        {
            var part = pattern.Kind == Kind.Pattern ? pattern.First(Kind.PatternPart) : null;
            switch (PatternPartSyntax.From(part)?.Choice)
            {
                case OneSegmentPatternPartSyntax or AnySegmentsPatternPartSyntax:
                    var wildcard = TreeReading.FirstToken(part!);
                    return error.With(wildcard.Span, $"'{wildcard.Text}' needs a dotted name, as in '**.Main'; use 'any' to match every symbol");
                case NamePartSyntax { Identifier: { } name, GenericSuffix: not null }:
                    return error.With(name.Token.Span, $"'{name.Text}' is not qualified; write its full name, or 'is {name.Text}<…>'");
                default:
                    return null;
            }
        }

        /// <summary>
        /// For an error in place of a line of a rule's or case's block, the Rule or RuleCase
        /// node; otherwise null. A line the parser stopped in partway holds its error.
        /// </summary>
        private static Node? RuleBlockOf(Diagnostic error)
        {
            if (error.Node.Kind is not (Kind.Error or Kind.Misplaced) || error.At == Position.RuleCase_String)
            {
                return null;
            }

            var i = error.Path.Count - 1;
            var line = error.Node;
            if (error.Path[i].Children.Count == 1 && i > 0)
            {
                // A line's node that holds nothing but the error is the line.
                line = error.Path[i--];
            }

            var inBody = error.Path[i].Kind == Kind.RuleBody && i > 0;
            var block = inBody ? error.Path[--i] : error.Path[i];
            return block.Kind is Kind.Rule or Kind.RuleCase
                && (inBody || block.Children.TakeWhile(c => c != line).Any(c => c is Leaf { Terminal: "INDENT" }))
                ? block
                : null;
        }

        /// <summary>
        /// A rule's or case's line that didn't parse. One that starts as a line of the block
        /// reports what is wrong with it read as that line; a <c>becomes</c> block belongs to
        /// a fix's example; any other lists the block's lines.
        /// </summary>
        private static Diagnostic RuleLineError(Diagnostic error, Node block)
        {
            var first = TreeReading.FirstLeaf(error.Node)?.Token;
            if (first is { } token && (TreeReading.IsSetting(token) || (block.Kind == Kind.Rule && token.IsKeyword("case")) || TreeReading.StartsBodyLine(token)))
            {
                return error.Node.Kind == Kind.Error && error.Inner is { } inner && error.Span.Start == token.Span.Start ? inner : error;
            }

            if (first is { } becomes && becomes.IsKeyword("becomes"))
            {
                return error.With(becomes.Span, BecomesOutsideFix);
            }

            if (first is { Kind: TokenKind.Keyword, Text: "in" or "to" or "when" } clause)
            {
                return error.With(clause.Span, ClauseOutsideEffect($"'{clause.Text}'"));
            }

            return error.Expecting(block.Kind == Kind.Rule
                ? "a setting, an effect ('forbid', 'require', 'restrict' or 'effect'), 'case', 'fix' or an example"
                : "an effect ('forbid', 'require', 'restrict' or 'effect'), 'fix' or an example");
        }

        /// <summary>
        /// For an error in place of a line of a fix's block, the Fix node and that line;
        /// otherwise null. A line the parser stopped in partway holds its error.
        /// </summary>
        private static (Node Fix, Node Line)? FixLineOf(Diagnostic error)
        {
            if (error.Node.Kind is not (Kind.Error or Kind.Misplaced))
            {
                return null;
            }

            var i = error.Path.Count - 1;
            var line = error.Node;
            if (error.Path[i].Kind != Kind.FixBody && error.Path[i].Children.Count == 1 && i > 0)
            {
                // A line's node that holds nothing but the error is the line.
                line = error.Path[i--];
            }

            return error.Path[i].Kind == Kind.FixBody && i > 0 && error.Path[i - 1] is { Kind: Kind.Fix } fix
                ? (fix, line)
                : null;
        }

        /// <summary>
        /// A fix's line that didn't parse, read in order with the lines before it. A fix has no
        /// nonexamples. The <c>becomes</c> block of an example that failed has that example's
        /// error, and no other. A line that is no example lists the fix actions. A fix whose
        /// first line didn't parse keeps the parser's words.
        /// </summary>
        private static Diagnostic? FixLineError(Diagnostic error, Node fix, Node target)
        {
            if (TreeReading.HeaderError(fix) != null)
            {
                return error;
            }

            var exampleFailed = false;
            var examples = false;
            foreach (var line in TreeReading.FixLines(fix))
            {
                var (inner, _) = TreeReading.Unwrap(line);
                if (TreeReading.FirstLeaf(line)?.Token is not { } first)
                {
                    continue;
                }

                if (first.IsKeyword("nonexample"))
                {
                    if (line == target)
                    {
                        return error.With(first.Span, "A fix's examples show what it writes, so a fix has no nonexamples; put the nonexample in the rule");
                    }

                    continue;
                }

                if (first.IsKeyword("becomes") && exampleFailed)
                {
                    if (line == target)
                    {
                        return null;
                    }

                    exampleFailed = false;
                    continue;
                }

                exampleFailed = false;
                if (first.IsKeyword("example"))
                {
                    examples = true;
                    exampleFailed = inner.Kind != Kind.FixExample || inner.ErrorAtEnd() != null;
                }
                else if (line == target && examples && inner.Kind == Kind.ConditionLine && first.IsKeyword("custom"))
                {
                    // The parser read a 'custom' action after the examples as a condition.
                    return error.With(first.Span, "A fix's actions come before its examples");
                }
                else if (line == target && inner.Kind != Kind.FixAction && error.Span.Start == first.Span.Start)
                {
                    return error.Expecting("a fix action ('add', 'remove', 'substitute', 'todo' or 'custom')");
                }

                if (line == target)
                {
                    return error;
                }
            }

            return error;
        }

        /// <summary>
        /// A line out of place elsewhere: a <c>becomes</c> block in a selector, and a <c>using</c>,
        /// which the language dropped for <c>alias</c>, and a header or <c>alias</c> after the
        /// file's first line or its items.
        /// </summary>
        private static Diagnostic OtherLineError(Diagnostic error, Node parent, Token first)
        {
            var inSelector = parent.Kind == Kind.SelectorBlock
                || (parent.Kind == Kind.SelectorItem && parent.Children.Count == 1 && error.Path.Count > 1 && error.Path[error.Path.Count - 2].Kind == Kind.SelectorBlock);
            if (inSelector && first.IsKeyword("becomes"))
            {
                return error.With(first.Span, BecomesOutsideFix);
            }

            if (first.Text == "using" && parent.Kind is Kind.File or Kind.FileBody)
            {
                return error.With(first.Span, UsingError(null, string.Join(".", TreeReading.Leaves(error.Node).Select(l => l.Token).Skip(1).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text))));
            }

            if (error.Node.Kind != Kind.Misplaced || parent.Kind is not (Kind.File or Kind.FileBody))
            {
                return error;
            }

            return error.Node.Children.OfType<Node>().FirstOrDefault() switch
            {
                { Kind: Kind.Header } => error.With(first.Span, $"Expected 'rule', 'selector', 'prelude', 'target', 'package' or 'assembly', found '{first.Text}'"),
                { Kind: Kind.Alias } alias when alias.ErrorAtEnd() == null => error.With(first.Span, "An 'alias' must come before other items"),
                _ => error,
            };
        }

        /// <summary>A C# using directive's error, with the <c>alias</c> to write in its place.</summary>
        /// <param name="name">The directive's own alias; null without one.</param>
        /// <param name="target">A namespace or type. One without a dot needs no alias, so the error shows another.</param>
        internal static string UsingError(string? name, string target)
        {
            var alias = name != null || target.Contains('.')
                ? $"{name ?? target.Substring(target.LastIndexOf('.') + 1)} {target}"
                : "Mvc Microsoft.AspNetCore.Mvc";
            return $"There is no 'using'; write names in full, or shorten them with 'alias', as in 'alias {alias}'";
        }

        public sealed partial class FileSyntax
        {
            /// <summary>The items of the file's body that parsed as items.</summary>
            public IReadOnlyList<ItemSyntax> Items => FileBody?.Items ?? System.Array.Empty<ItemSyntax>();

            /// <summary>The rules that parsed as rules, with those the parser stopped in.</summary>
            public IReadOnlyList<RuleSyntax> Rules => ItemNodes(Kind.Rule).Select(n => new RuleSyntax(n)).ToList();

            /// <summary>The selectors that parsed as selectors, with those the parser stopped in.</summary>
            public IReadOnlyList<SelectorSyntax> Selectors => ItemNodes(Kind.Selector).Select(n => new SelectorSyntax(n)).ToList();

            private IEnumerable<Node> ItemNodes(Kind kind) => Node.Children.OfType<Node>()
                .SelectMany(c => c.Kind == Kind.FileBody ? c.Children.OfType<Node>() : new[] { c })
                .Select(c => TreeReading.Unwrap(c).Node)
                .Select(n => n.Kind == Kind.Item && n.Children.OfType<Node>().FirstOrDefault() is { } item ? TreeReading.Unwrap(item).Node : n)
                .Where(n => n.Kind == kind);
        }

        public sealed partial class RuleSyntax
        {
            /// <summary>
            /// The rule's body, or each case's body in order. A line the parser read out of
            /// order is in neither; the Binder reports it.
            /// </summary>
            public IReadOnlyList<RuleBodySyntax> Bodies => RuleBody is { } body
                ? new[] { body }
                : RuleCases.Select(c => c.RuleBody).OfType<RuleBodySyntax>().ToList();
        }

        /// <summary>Effect ::= Verb | 'effect' EffectBlock</summary>
        public sealed partial class EffectSyntax
        {
            /// <summary>
            /// The effect's lines in order: its verb's line alone, or the lines of its
            /// <c>effect</c> block. A line the parser couldn't read is the Error node in its place,
            /// and a line it read out of place is the Misplaced node; their errors are already
            /// reported.
            /// </summary>
            public IReadOnlyList<EffectPart> Lines
            {
                get
                {
                    var lines = new List<EffectPart>();
                    if (Node.Kind == Kind.Verb)
                    {
                        // A verb's line the parser read out of place, as a rule's line.
                        lines.Add(new EffectPart(new VerbSyntax(Node)));
                        return lines;
                    }

                    if (Choice?.Value is VerbSyntax verb)
                    {
                        lines.Add(new EffectPart(verb));
                        return lines;
                    }

                    var block = Node.First(Kind.EffectBlock) is { } node ? new EffectBlockSyntax(node) : null;
                    foreach (var line in block?.Lines ?? System.Array.Empty<EffectBlockLine>())
                    {
                        switch (line.Value)
                        {
                            case EffectLineSyntax { Choice.Value: VerbSyntax read }:
                                lines.Add(new EffectPart(read));
                                break;
                            case EffectLineSyntax { Choice.Value: ClauseSyntax clause }:
                                lines.Add(new EffectPart(clause));
                                break;
                            case EffectLineSyntax unread:
                                lines.Add(new EffectPart(new ErrorSyntax(unread.Node)));
                                break;
                            case ErrorSyntax error:
                                lines.Add(new EffectPart(error));
                                break;
                            case MisplacedSyntax misplaced:
                                lines.Add(new EffectPart(misplaced));
                                break;
                        }
                    }

                    return lines;
                }
            }
        }

        /// <summary>A line of an effect: its verb's, a clause's, or one the parser couldn't read.</summary>
        public union EffectPart(VerbSyntax, ClauseSyntax, ErrorSyntax, MisplacedSyntax);

        /// <summary>Conditions ::= ConditionLine ConditionBlock? | ConditionBlock</summary>
        public sealed partial class ConditionsSyntax
        {
            /// <summary>
            /// The lines of a verb's or clause's conditions, joined by AND: the keyword's own line,
            /// then the block's. A line the parser couldn't read is the Error node in its place, or
            /// the one it ends with, and a line it read out of place is the Misplaced node; their
            /// errors are already reported.
            /// </summary>
            public IReadOnlyList<ConditionBlockLine> Lines
            {
                get
                {
                    var lines = new List<ConditionBlockLine>();
                    Node? line = null, broken = null;
                    foreach (var child in Node.Children.OfType<Node>().TakeWhile(c => c.Kind != Kind.ConditionBlock))
                    {
                        switch (child.Kind)
                        {
                            case Kind.ConditionLine:
                                line = child;
                                break;
                            case Kind.Error:
                                broken = child;
                                break;
                        }
                    }

                    if (broken != null)
                    {
                        lines.Add(new ConditionBlockLine(new ErrorSyntax(broken)));
                    }
                    else if (line != null)
                    {
                        lines.Add(Read(line));
                    }

                    foreach (var blockLine in ConditionBlock?.Lines ?? System.Array.Empty<ConditionBlockLine>())
                    {
                        switch (blockLine.Value)
                        {
                            case ConditionLineSyntax read:
                                lines.Add(Read(read.Node));
                                break;
                            case ErrorSyntax error:
                                lines.Add(new ConditionBlockLine(error));
                                break;
                            case MisplacedSyntax misplaced:
                                lines.Add(new ConditionBlockLine(misplaced));
                                break;
                        }
                    }

                    return lines;
                }
            }

            private static ConditionBlockLine Read(Node line) =>
                line.ErrorAtEnd() is { } error ? new ConditionBlockLine(new ErrorSyntax(error)) : new ConditionBlockLine(new ConditionLineSyntax(line));
        }

        /// <summary>
        /// A line of conditions: the line, or the Error node it ends with where the parser
        /// couldn't read the rest of it.
        /// </summary>
        private static BlockLine ConditionLine(Node line) =>
            line.ErrorAtEnd() is { } error ? new BlockLine(new ErrorSyntax(error)) : new BlockLine(new LineSyntax(line));

        /// <summary>Selector ::= 'selector' Identifier ( Line SelectorBlock? | SelectorBlock )</summary>
        public sealed partial class SelectorSyntax
        {
            /// <summary>
            /// The lines of the selector's conditions, joined by AND: the first line, then the
            /// block's lines that aren't examples. A line the parser couldn't read is the Error
            /// node in its place, and a line it read out of place is the Misplaced node; their
            /// errors are already reported.
            /// </summary>
            public IReadOnlyList<BlockLine> ConditionLines
            {
                get
                {
                    var lines = new List<BlockLine>();

                    // A missing name is an error in the selector's first part, which isn't a condition.
                    var header = Identifier == null ? TreeReading.HeaderError(Node) : null;
                    Node? line = null, broken = null;
                    foreach (var child in Node.Children.OfType<Node>().TakeWhile(c => c.Kind != Kind.SelectorBlock))
                    {
                        switch (child.Kind)
                        {
                            case Kind.Line:
                                line = child;
                                break;
                            case Kind.Error when child != header:
                                broken = child;
                                break;
                        }
                    }

                    if (broken != null)
                    {
                        lines.Add(new BlockLine(new ErrorSyntax(broken)));
                    }
                    else if (line != null)
                    {
                        lines.Add(ConditionLine(line));
                    }

                    foreach (var blockLine in SelectorBlock?.Lines ?? System.Array.Empty<SelectorBlockLine>())
                    {
                        switch (blockLine.Value)
                        {
                            case SelectorItemSyntax { Choice: LineSyntax condition }:
                                lines.Add(ConditionLine(condition.Node));
                                break;

                            // An example that didn't parse isn't a condition.
                            case ErrorSyntax error when !StartsExample(error.Node):
                                lines.Add(new BlockLine(error));
                                break;
                            case MisplacedSyntax misplaced when misplaced.Line.Value is not ExampleSyntax:
                                lines.Add(new BlockLine(misplaced));
                                break;
                        }
                    }

                    return lines;
                }
            }

            /// <summary>The selector's examples, in order: its <c>example</c> and <c>nonexample</c> lines that parsed.</summary>
            public IReadOnlyList<ExampleSyntax> Examples =>
                (SelectorBlock?.Lines ?? System.Array.Empty<SelectorBlockLine>())
                    .Select(l => l.Value is SelectorItemSyntax { Choice: ExampleSyntax example } && example.Node.ErrorAtEnd() == null ? example : null)
                    .OfType<ExampleSyntax>()
                    .ToList();

            /// <summary>
            /// Where the conditions start: the first token after the selector's name, or after the
            /// error in its place. A selector without conditions is missing them there.
            /// </summary>
            internal int ConditionsStart
            {
                get
                {
                    var header = Identifier == null ? TreeReading.HeaderError(Node) : null;
                    var after = header?.Span.End ?? Identifier?.Token.Span.End ?? TreeReading.FirstToken(Node).Span.End;
                    return TreeReading.NextStart(Node, after);
                }
            }

            private static bool StartsExample(Node line) =>
                TreeReading.FirstLeaf(line)?.Token is { } first && (first.IsKeyword("example") || first.IsKeyword("nonexample"));
        }

        /// <summary>Fix ::= 'fix' String FixBody?</summary>
        public sealed partial class FixSyntax
        {
            /// <summary>
            /// True when the fix has no action lines, so it is derived from the effect. A line
            /// that isn't an example is an action, even when it fails.
            /// </summary>
            public bool Derived
            {
                get
                {
                    var exampleFailed = false;
                    foreach (var line in TreeReading.FixLines(Node))
                    {
                        var (inner, _) = TreeReading.Unwrap(line);
                        if (TreeReading.FirstLeaf(line)?.Token is not { } first || first.IsKeyword("nonexample"))
                        {
                            continue;
                        }

                        if (first.IsKeyword("becomes") && exampleFailed)
                        {
                            // The 'becomes' block of an example whose first part failed.
                            exampleFailed = false;
                            continue;
                        }

                        exampleFailed = false;
                        if (first.IsKeyword("example"))
                        {
                            exampleFailed = inner.Kind != Kind.FixExample || inner.ErrorAtEnd() != null;
                            continue;
                        }

                        return false;
                    }

                    return true;
                }
            }
        }

        /// <summary>FixExample ::= 'example' ( String? FileName? CodeBlock | Integer ) NEWLINE 'becomes' FileName? CodeBlock</summary>
        public sealed partial class FixExampleSyntax
        {
            /// <summary>The first block's path, from <c>in "path"</c> before <c>becomes</c>.</summary>
            public Token? Path => Side(after: false).Path;

            /// <summary>The first block; null for <c>example N</c>, which takes the Nth of the body's examples.</summary>
            public Token? Before => Side(after: false).Code;

            /// <summary>The path after <c>becomes</c>: the document's once the fix has run.</summary>
            public Token? AfterPath => Side(after: true).Path;

            /// <summary>The block after <c>becomes</c>: the code once the fix has run.</summary>
            public Token? After => Side(after: true).Code;

            private (Token? Path, Token? Code) Side(bool after)
            {
                var becomes = false;
                Token? path = null, code = null;
                foreach (var child in Node.Children)
                {
                    switch (child)
                    {
                        case Leaf { Terminal: "'becomes'" }:
                            becomes = true;
                            break;
                        case Leaf { Terminal: "CodeBlock" } leaf when becomes == after:
                            code = leaf.Token;
                            break;
                        case Node { Kind: Kind.FileName } file when becomes == after:
                            path = file.Find("String")?.Token;
                            break;
                    }
                }

                return (path, code);
            }
        }

        /// <summary>GenericSuffix ::= '&lt;' ','* '&gt;' | '&lt;' TypeArgument ( ',' TypeArgument )* '&gt;'</summary>
        public sealed partial class GenericSuffixSyntax
        {
            /// <summary>The arity of an open generic suffix: <c>&lt;,&gt;</c> is 2. Zero for a closed one.</summary>
            public int OpenArity => TypeArguments.Count > 0 ? 0 : 1 + Node.FindAll("','").Count();
        }

        /// <summary>TypeArgument ::= TypeRef | '$' Identifier</summary>
        public sealed partial class TypeArgumentSyntax
        {
            public override string ToString() => Choice?.Value switch
            {
                TypeRefSyntax type => type.ToString(),
                VariableTypeArgumentSyntax variable => variable.ToString(),
                _ => "",
            };
        }

        /// <summary>A type variable, as in <c>$T</c>.</summary>
        public sealed partial class VariableTypeArgumentSyntax
        {
            /// <summary>The variable as written, with its '$': <c>$T</c>; null when the parser stopped before its name.</summary>
            public string? Name => Identifier is { } name ? "$" + name.Text : null;

            public override string ToString() => Name ?? "$";
        }

        /// <summary>A type reference as written, without spaces: <c>System.Collections.Generic.List&lt;int&gt;</c>.</summary>
        public sealed partial class TypeRefSyntax
        {
            public override string ToString() => string.Join(".", NameParts);
        }

        public sealed partial class NamePartSyntax
        {
            public override string ToString()
            {
                var name = Identifier?.Text ?? "";
                return GenericSuffix switch
                {
                    null => name,
                    { OpenArity: > 0 } open => $"{name}<{new string(',', open.OpenArity - 1)}>",
                    { } closed => $"{name}<{string.Join(", ", closed.TypeArguments)}>",
                };
            }
        }

        /// <summary>A pattern as written, wildcards included: <c>Contoso.**.Infrastructure</c>.</summary>
        public sealed partial class PatternSyntax
        {
            /// <summary>Whether a part is <c>*</c> or <c>**</c>.</summary>
            public bool HasWildcards => PatternParts.Any(p => p.Choice is not NosfyGrammar.NamePartSyntax);

            public override string ToString() => string.Join(".", PatternParts);
        }

        public sealed partial class PatternPartSyntax
        {
            public override string ToString() => Choice switch
            {
                NamePartSyntax name => name.ToString(),
                OneSegmentPatternPartSyntax => "*",
                AnySegmentsPatternPartSyntax => "**",
                null => "",
            };
        }
    }
}
