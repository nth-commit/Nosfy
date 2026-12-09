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
            TokenKind.InlineCode => "a `…` template",
            TokenKind.AttributeCode => "an attribute",
            TokenKind.CodeBlock => "code block",
            TokenKind.Newline => "the end of the line",
            TokenKind.Indent => "an indented line",
            TokenKind.Dedent => "the end of the line",
            TokenKind.Error => $"'{token.Text}'",
            _ => null,
        };

        private const string ATest = "a test, such as a name, a kind or a modifier";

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
            TokenKind.InlineCode => "a `…` template",
            TokenKind.AttributeCode => "an attribute in brackets, as in 'add [System.Obsolete]',",

            Kind.Line or Kind.Tests or Kind.Test or Kind.Block or Kind.SelectorItem or Kind.DeclarationHeader => ATest,
            Kind.Occurrence => "what the effect flags: 'reference', 'conversion', an attribute such as '[System.Obsolete]', 'modifier', a name test such as 'suffix=\"Async\"', 'file=' or 'base'",
            Kind.Part => "a part of a declaration: an attribute such as '[System.Obsolete]', 'modifier', a name test such as 'suffix=\"Async\"', 'file=' or 'base'",
            Kind.EffectLine => "the occurrence, or a clause: 'on', 'inside', 'outside', 'via', 'not via' or 'where'",
            Kind.EffectBlock => "the occurrence or the clauses, one per line, indented on the lines below",
            Kind.Clause or Kind.ClauseWord => "a clause: 'on', 'inside', 'outside', 'via', 'not via' or 'where'",
            Kind.File => "'namespace', 'alias', 'rule', 'selector', 'prelude', 'target', 'package' or 'assembly'",
            Kind.Item => "'alias', 'rule', 'selector', 'prelude', 'target', 'package' or 'assembly'",
            Kind.Setting => "a setting",
            Kind.Severity => "error, warning, info or hidden",
            Kind.FixAction => "a fix action ('rename to', 'replace with', 'add', 'remove' or 'custom')",
            Kind.FixPlace => "'to member', 'to type', 'from member' or 'from type'",
            Kind.Template => "a `…` template or a code block",
            Kind.Modifier => "a modifier",
            Kind.Capitalization => "pascal_case, camel_case, all_upper, all_lower or first_word_upper",
            Kind.Facet => "'prefix=', 'suffix=', 'word=' or 'capitalization='",
            Kind.Literals => "a string, as in \"Async\"",
            Kind.PatternPart => "a name",

            Position.Header_QualifiedName => "the rule set's namespace",
            Position.Header_Version_Integer or Position.Header_Version_Integer2 => "a version number",
            Position.Alias_Identifier => "an alias name",
            Position.Alias_Equals => "'=', as in 'alias Mvc = Microsoft.AspNetCore.Mvc'",
            Position.Alias_QualifiedName => "the full name of a namespace or type",
            Position.Selector_Identifier => "a selector name",
            Position.Selector_Choice => "'=' and the selector's test, or its tests indented on the lines below",
            Position.Target_String => "a target framework",
            Position.Package_Package_String => "a package ID, as in \"Microsoft.EntityFrameworkCore\"",
            Position.Package_Version => "the package's version, as in 'version=\"8.0.0\"'",
            Position.Package_Equals_String => "the package's version, as in \"8.0.0\"",
            Position.PreludeAssembly_String => "an assembly name, as in \"Contoso.Clocks\"",
            Position.Assembly_String => "an assembly name, as in \"Contoso.Orders\"",
            Position.Assembly_Indent => "what the assembly provides, indented on the lines below, as in 'provides Contoso.Orders.**'",
            Position.Rule_Identifier => "a rule ID",
            Position.Rule_String => "a rule title",
            Position.Rule_Indent => "the rule's settings and effect, indented on the lines below",
            Position.RuleCase_Indent => "the case's effect, indented on the lines below",
            Position.Fix_String => "a fix title",
            Position.FixAction_String => "the new name, as in \"{name}Async\"",
            Position.FixAction_To => "'to' and the new name, as in 'rename to \"{name}Async\"'",
            Position.FixAction_With => "'with' and the C#, as in 'replace with `global::System.DateTime.UtcNow`'",
            Position.FixAction_Identifier => "a method name",
            Position.FixAction_OpenBracket => "an attribute in brackets, as in 'remove [System.Obsolete]',",
            Position.Test_Identifier => "a method name",
            Position.Test_In => "'in', as in 'declared in Contoso.Domain'",
            Position.Test_Literals or Position.Part_Literals or Position.FileName_String => "a file name, as in \"{name}.cs\"",
            Position.FixExample_Choice => "a code block, or the number of one of the rule's examples, as in 'example 1'",
            Position.FixExample_Newline or Position.FixExample_Becomes => "'becomes' on the next line, at the same indentation as 'example', with the code once the fix has run",
            Position.Occurrence_To => "'to' and the type converted to, as in 'conversion System.Linq.IQueryable to System.Collections.IEnumerable'",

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
            Kind.Rule or Kind.RuleBody => line is Kind.Setting or Kind.RuleCase or Kind.Effect or Kind.Fix or Kind.Example,
            Kind.RuleCase => line is Kind.Setting or Kind.Effect or Kind.Fix or Kind.Example,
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
        /// a header out of place, a <c>using</c>, a type variable that isn't a type argument, a
        /// clause where a test goes, a second test on a line, and the words of the language's
        /// earlier syntax, which say what replaced them. Drops the error where a rule's or case's
        /// block ended early, and where a fix's example failed before its <c>becomes</c> block:
        /// the Binder reports the first, and the example's error covers the second.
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

            if (report == null)
            {
                return;
            }

            var word = FoundWord(report.Found);
            if (word == "$")
            {
                report = report.With(report.Span, $"{report.Message}; a type variable such as '$T' stands for a type argument, as in 'IHandler<$T>'");
            }
            else if (error.At is Position.Facet_Prefix_Equals or Position.Facet_Suffix_Equals or Position.Facet_Word_Equals or Position.Facet_Capitalization_Equals
                    or Position.Part_Equals or Position.Test_Equals or Position.FileName_Equals or Position.Package_Equals or Position.PreludeAssembly_Equals
                && TokenBefore(error) is { } key)
            {
                var value = key.Text switch
                {
                    "capitalization" => "pascal_case",
                    "file" => "\"{name}.cs\"",
                    "version" => "\"8.0.0\"",
                    "assembly" => "\"Contoso.Clocks\"",
                    _ => "\"Async\"",
                };
                report = report.With(report.Span, $"{report.Message}; write '{key.Text}=' and the value, with nothing between, as in '{key.Text}={value}'");
            }
            else if (error.At == Position.Effect_Choice2 && report.Found == "the end of the line" && FirstKeyword(error) is { } verb)
            {
                report = report.With(report.Span, verb == "require"
                    ? "A 'require' needs the part each declaration must have, as in 'require modifier sealed', with 'on class' under it"
                    : "A 'forbid' needs what it forbids, as in 'forbid reference System.Console'; to forbid every reference in a place, write 'forbid reference any' with 'inside Contoso.Domain' under it");
            }
            else if (word is "on" or "inside" or "outside" or "via" or "where" && (InTests(error) || error.Path[error.Path.Count - 1].Kind is Kind.Effect or Kind.EffectLine))
            {
                report = report.With(report.Span, ClauseInTests(word, error));
            }
            else if (word != null && Replaced(word, error) is { } hint)
            {
                report = report.With(report.Span, $"{report.Message}; {hint}");
            }
            else if (error.At == Position.Parameter_Choice && report.Found != "the end of the line")
            {
                report = report.With(report.Span, $"{report.Message}; a parameter list holds parameter types and '..', as in 'Join(.., char, ..)'");
            }
            else if (error.At == Position.Occurrence_Choice && report.Found == "'custom'")
            {
                report = report.With(report.Span, $"{report.Message}; to test a reference with a method that takes a Reference, write 'where custom M'; to test the symbol it refers to, put 'reference' on a line of its own under the verb, with its tests indented under it");
            }
            else if (error.At == Position.Occurrence_Choice && word != null && error.Path.Count > 0
                && TreeReading.Leaves(error.Path[error.Path.Count - 1]).Concat(TreeReading.Leaves(error.Node)).Any(l => l.Token.Text == "as"))
            {
                report = report.With(report.Span, $"{report.Message}; write a conversion as 'conversion X to Y'");
            }
            else if (error.At == Position.Occurrence_Choice && word is "at")
            {
                report = report.With(report.Span, $"{report.Message}; leave out 'at', and write the declaration's test under 'on'");
            }
            else if (error.At == Position.Occurrence_Choice && report.Found.StartsWith("identifier '", System.StringComparison.Ordinal))
            {
                report = report.With(report.Span, $"{report.Message}; to report where a symbol is used, write 'reference' before it, as in 'forbid reference System.Console'");
            }
            else if (TokenBefore(error) is { Kind: TokenKind.Keyword, Text: "either" or "except" } list && report.Found != "the end of the line")
            {
                report = report.With(report.Span, $"{report.Message}; '{list.Text}' takes the lines indented under it, one test on each, as in '{list.Text}' over 'public' and 'protected'");
            }
            else if (TokenBefore(error) is { Kind: TokenKind.Identifier } removed && Replaced(removed.Text, error) is { } replacedHint)
            {
                // A word the language no longer has reads as a name, so the error lands on the word after it.
                report = report.With(removed.Span, $"'{removed.Text}' is not a test; {replacedHint}");
            }
            else if (AfterTest(error) && word != null && ClauseOf(error) is { } placeClause && word is not ("or" or "not"))
            {
                report = report.With(report.Span, $"{report.Message}; for either of two places, join them with 'or', as in '{placeClause} Contoso.Cli or Contoso.Web'");
            }
            else if (word != null && report.Found != "the end of the line"
                && (error.At == Position.Selector_SelectorBlock2
                    || (error.Node.Kind == Kind.Error && error.Path.Count > 0 && error.Path[error.Path.Count - 1] is { Kind: Kind.Selector } selector
                        && TreeReading.Leaves(selector).Any(l => l.Token.Text == "=" && l.Token.Span.End <= error.Span.Start))))
            {
                report = report.With(report.Span, $"{report.Message}; a selector written with '=' has its test on that line; for two or more tests, leave out the '=' and put each on a line of its own under the selector's name");
            }
            else if (AfterTest(error) && word != null && (char.IsLetter(word[0]) || word is "*" or "**" or "["))
            {
                report = report.With(report.Span, $"{report.Message}; each test goes on a line of its own, so put it on the line under, indented, where it refines the line above, as in 'type' over 'not nested'");
            }
        }

        /// <summary>The word a syntax error found, without its quotes: a keyword's, a punctuation's or an identifier's text. Null for any other token.</summary>
        private static string? FoundWord(string found)
        {
            if (found.StartsWith("identifier '", System.StringComparison.Ordinal))
            {
                return found.Substring("identifier '".Length).TrimEnd('\'');
            }

            return found.Length > 2 && found[0] == '\'' && found[found.Length - 1] == '\'' ? found.Substring(1, found.Length - 2) : null;
        }

        /// <summary>Whether a parser's error stands among a line's tests, where a test or the end of the line goes.</summary>
        private static bool InTests(Diagnostic error) =>
            error.Path.Any(n => n.Kind is Kind.Tests or Kind.Line or Kind.Block or Kind.SelectorBlock or Kind.Selector or Kind.Test);

        /// <summary>Whether a parser's error follows a whole test on a line, where only 'or' or the end of the line may follow.</summary>
        private static bool AfterTest(Diagnostic error) =>
            error.At is Position.Tests_Or or Position.Line_Block or Position.Selector_SelectorBlock
            || (error.Path.Count > 0 && error.Path[error.Path.Count - 1].Kind is Kind.Tests or Kind.Line && error.Node.Kind == Kind.Error)
            || (error.Node.Kind == Kind.Error && error.Path.Count > 0
                && error.Path[error.Path.Count - 1] is { Kind: Kind.Effect or Kind.EffectLine } line
                && line.First(Kind.Occurrence) is { } occurrence
                && TreeReading.FirstLeaf(occurrence)?.Token is { Kind: TokenKind.Keyword, Text: "reference" or "conversion" });

        /// <summary>The clause word of the 'inside', 'outside' or 'via' clause a parser's error stands in; null in any other place.</summary>
        private static string? ClauseOf(Diagnostic error) =>
            error.Path.LastOrDefault(n => n.Kind == Kind.Clause) is { } clause
            && TreeReading.Leaves(clause).Select(l => l.Token).FirstOrDefault(t => t.Text is "inside" or "outside" or "via") is { } word
                ? word.Text
                : null;

        /// <summary>The keyword the node a parser's error stands in starts with; null when it starts with something else.</summary>
        private static string? FirstKeyword(Diagnostic error) =>
            error.Path.Count > 0 && TreeReading.FirstLeaf(error.Path[error.Path.Count - 1])?.Token is { Kind: TokenKind.Keyword } token ? token.Text : null;

        /// <summary>The last token before a parser's error in the node it stands in, past the layout tokens; null when there is none.</summary>
        private static Token? TokenBefore(Diagnostic error) =>
            error.Path.Count == 0
                ? null
                : TreeReading.Leaves(error.Path[error.Path.Count - 1])
                    .Select(leaf => leaf.Token)
                    .Where(token => token.Kind is not (TokenKind.Newline or TokenKind.Indent or TokenKind.Dedent) && token.Span.End <= error.Span.Start)
                    .LastOrDefault();

        /// <summary>The error for a clause word among a line's tests.</summary>
        private static string ClauseInTests(string word, Diagnostic error)
        {
            var inSelector = error.Path.Any(n => n.Kind == Kind.Selector);
            if (inSelector)
            {
                return word is "inside" or "on"
                    ? $"'{word}' is a clause of an effect, and a selector tests a symbol on its own; to test the declarations around it, write 'declared in', as in 'declared in Contoso.Domain'"
                    : $"'{word}' is a clause of an effect, and a selector tests a symbol on its own";
            }

            var clause = $"'{word}' is a clause, so it goes on a line of its own, indented under the verb";
            return word is "inside" or "on" ? $"{clause}; to test the declarations around a symbol, write 'declared in'" : clause;
        }

        /// <summary>
        /// What replaced a word of the language's earlier syntax, where the parser found it; null
        /// for a word that is still the language's, where nothing more needs saying.
        /// </summary>
        private static string? Replaced(string word, Diagnostic error) => word switch
        {
            "effect" => "there is no 'effect' block: write 'forbid' or 'require', then the occurrence and its clauses, as in 'forbid reference System.Console' with 'inside method' under it",
            "restrict" => "'restrict X to P' is gone: write 'forbid reference X' with 'outside P' under it",
            "when" => "'when' is now 'on', which tests the declaration that owns the part, as in 'require modifier sealed' with 'on class' under it",
            "in" when error.Path.Any(n => n.Kind == Kind.Selector) => "a selector tests a symbol on its own; write 'declared in X' for the declarations around it",
            "in" => "write 'inside X' for where an occurrence is written, or 'declared in X' for the declarations around a symbol",
            "to" => "'to' only follows a conversion's types, as in 'conversion A to B'; for where an occurrence may be, write 'outside P'",
            "as" => "write a conversion as 'conversion X to Y'",
            "neither" or "typeparam" or "localfunction" => RemovedTestWord(word),
            "local function" => "write 'local_function'",
            "statement" when error.Path.Any(n => n.Kind == Kind.FixAction) || TokenBefore(error) is { Text: "remove" } => "'remove statement' is gone; write the change with 'replace with', or as a 'custom' fix",
            "assembly" when InTests(error) => "the 'assembly' test is gone; test the namespace instead, as in 'Contoso.Orders.**'",
            "derives" or "implements" => "write 'base X', which holds when a base class or interface, at any depth, matches X",
            "is" => "write 'any X' for X and the types deriving from or implementing it, or 'base X' for those types alone",
            "attribute" => "write an attribute in brackets, as in '[System.Obsolete]'",
            "parameters" => "write the parameter list after the name or kind, as in 'WriteLine(string)', or 'method(.., Order, ..)' for a parameter anywhere",
            "substitute" => "write 'rename to \"…\"' for a declaration's name, or 'replace with `…`' for a reference's code",
            "todo" => "write '$todo(\"note\")' inside a template",
            "site" => "write 'to member' or 'to type'",
            "on" when error.Path.Any(n => n.Kind == Kind.FixAction) => error.Path.Any(n => n.Kind == Kind.FixAction && TreeReading.FirstLeaf(n)?.Token.Text == "remove")
                ? "write 'from member' or 'from type'"
                : "write 'to member' or 'to type'",
            "declared" when error.Path.Any(n => n.Kind is Kind.Effect or Kind.EffectLine) && !InTests(error) => "'declared in' tests the declarations around a symbol; for where an occurrence is written, write 'inside X'",
            "case" when error.Path.Any(n => n.Kind is Kind.Tests or Kind.Test or Kind.Part or Kind.Occurrence or Kind.Effect or Kind.EffectLine) => "write 'capitalization=pascal_case', or another style",
            "prefix" or "suffix" or "word" or "capitalization" when error.At is Position.Facet_Prefix_Equals or Position.Facet_Suffix_Equals or Position.Facet_Word_Equals or Position.Facet_Capitalization_Equals => $"write '{word}=' and the value, as in '{word}={(word == "capitalization" ? "pascal_case" : "\"Async\"")}'",
            "(" => "parentheses only hold a parameter list after a name or kind; to group tests, put them on lines of their own, indented under the line they refine",
            "expression" => "write 'inside expression' or 'outside expression' as a clause",
            _ => null,
        };

        /// <summary>What replaced a test word of the language's earlier syntax that now reads as a name; null for any other word.</summary>
        internal static string? RemovedTestWord(string word) => word switch
        {
            "neither" => "'neither' is now 'except'",
            "typeparam" => "write 'type_parameter'",
            "localfunction" => "write 'local_function'",
            _ => null,
        };

        private const string BecomesOutsideFix = "Only an example inside a 'fix' has a 'becomes' block; indent the example under the fix it shows";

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

            if (first is { Kind: TokenKind.Keyword, Text: "on" or "inside" or "outside" or "via" or "where" } clause)
            {
                return error.With(clause.Span, $"'{clause.Text}' is a clause of an effect, so it goes under 'forbid' or 'require', indented");
            }

            return error.Expecting(block.Kind == Kind.Rule
                ? "a setting, an effect ('forbid' or 'require'), 'case', 'fix' or an example"
                : "an effect ('forbid' or 'require'), 'fix' or an example");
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
                    exampleFailed = inner.Kind != Kind.FixExample || inner.ErrorAtEnd() != null;
                }
                else if (line == target && inner.Kind != Kind.FixAction && error.Span.Start == first.Span.Start)
                {
                    return error.Expecting("a fix action ('rename to', 'replace with', 'add', 'remove' or 'custom')");
                }

                if (line == target)
                {
                    return error;
                }
            }

            return error;
        }

        /// <summary>
        /// A line out of place elsewhere: a <c>becomes</c> block in a selector, a <c>using</c>,
        /// which the language dropped for <c>alias</c>, and a header after the file's first line.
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
                // 'using Mvc = Microsoft.AspNetCore.Mvc' names its alias before the '='.
                var tokens = TreeReading.Leaves(error.Node).Select(l => l.Token).Skip(1).ToList();
                var equals = tokens.FindIndex(t => t.Text == "=");
                var name = equals > 0 && tokens.Take(equals).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text).LastOrDefault() is { } alias ? alias : null;
                var target = string.Join(".", tokens.Skip(equals + 1).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text));
                return error.With(first.Span, UsingError(name, target));
            }

            if (error.Node.Kind != Kind.Misplaced || parent.Kind is not (Kind.File or Kind.FileBody))
            {
                return error;
            }

            return error.Node.Children.OfType<Node>().FirstOrDefault() switch
            {
                { Kind: Kind.Header } => error.With(first.Span, $"Expected 'alias', 'rule', 'selector', 'prelude', 'target', 'package' or 'assembly', found '{first.Text}'"),
                _ => error,
            };
        }

        /// <summary>A C# using directive's error, with the <c>alias</c> to write in its place.</summary>
        /// <param name="name">The directive's own alias; null without one.</param>
        /// <param name="target">A namespace or type. One without a dot needs no alias, so the error shows another.</param>
        internal static string UsingError(string? name, string target)
        {
            var alias = name != null || target.Contains('.')
                ? $"{name ?? target.Substring(target.LastIndexOf('.') + 1)} = {target}"
                : "Mvc = Microsoft.AspNetCore.Mvc";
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

            /// <summary>The aliases that parsed as aliases, with those the parser stopped in.</summary>
            public IReadOnlyList<AliasSyntax> Aliases => ItemNodes(Kind.Alias).Select(n => new AliasSyntax(n)).ToList();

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

        /// <summary>Effect ::= ( 'forbid' | 'require' ) ( Occurrence EffectBlock? | EffectBlock )</summary>
        public sealed partial class EffectSyntax
        {
            /// <summary>The verb's token: 'forbid' or 'require'.</summary>
            public Token Verb => TreeReading.FirstToken(Node);

            /// <summary>
            /// The effect's indented lines in order: the occurrence, when it isn't on the verb's
            /// line, and the clauses. A line the parser couldn't read is the Error node in its
            /// place, and a line it read out of place is the Misplaced node; their errors are
            /// already reported.
            /// </summary>
            public IReadOnlyList<EffectBlockLine> Lines => EffectBlock?.Lines ?? System.Array.Empty<EffectBlockLine>();
        }

        /// <summary>Line ::= Tests Block?</summary>
        public sealed partial class LineSyntax
        {
            /// <summary>Whether the parser stopped partway through the line; its error is already reported.</summary>
            public bool Broken => Node.ErrorAtEnd() != null || Node.Children.OfType<Node>().Any(c => c.Kind == Kind.Error);
        }

        /// <summary>Selector ::= 'selector' Identifier ( '=' Tests SelectorBlock? | SelectorBlock )</summary>
        public sealed partial class SelectorSyntax
        {
            /// <summary>Whether the selector's test is on its own line, after '='.</summary>
            public bool OneLine => Node.Find("'='") != null;

            /// <summary>
            /// The lines of the selector's tests, joined by AND: the block's lines that aren't
            /// examples. A line the parser couldn't read is the Error node in its place, and a line
            /// it read out of place is the Misplaced node; their errors are already reported.
            /// For a one-line selector, the lines under it are examples only.
            /// </summary>
            public IReadOnlyList<BlockLine> TestLines
            {
                get
                {
                    var lines = new List<BlockLine>();
                    foreach (var blockLine in SelectorBlock?.Lines ?? System.Array.Empty<SelectorBlockLine>())
                    {
                        switch (blockLine.Value)
                        {
                            case SelectorItemSyntax { Choice: LineSyntax line }:
                                lines.Add(new BlockLine(line));
                                break;

                            // An example that didn't parse isn't a test.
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
            /// Where the tests start: the first token after the selector's name, or after the
            /// error in its place. A selector without tests is missing them there.
            /// </summary>
            internal int TestsStart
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
            /// <summary>The first block's path, from <c>file="path"</c> before <c>becomes</c>.</summary>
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

        /// <summary>TypeArgument ::= TypeRef | 'any' TypeRef | '$' Identifier</summary>
        public sealed partial class TypeArgumentSyntax
        {
            public override string ToString() => Choice?.Value switch
            {
                TypeRefSyntax type => type.ToString(),
                AnyTypeArgumentTypeArgumentSyntax any => $"any {any.TypeRef}",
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
