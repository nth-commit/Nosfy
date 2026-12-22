using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using MiniDsl;

namespace Nosfy.Compiler.Language
{
    /// <summary>
    /// The parser generated from nosfy.ebnf, which reads <see cref="NosfyLexer"/>'s tokens, with
    /// the hooks that put its errors in the language's words. <see cref="NosfyCompiler"/> binds
    /// the trees it makes.
    /// </summary>
    [GeneratedParser(typeof(NosfyLexer), MaxDepth = 16)]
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
            TokenKind.CodeBlock => "code block",
            TokenKind.Newline => "the end of the line",
            TokenKind.Indent => "an indented line",
            TokenKind.Dedent => "the end of the line",
            TokenKind.Error => $"'{token.Text}'",
            _ => null,
        };

        private const string AFilter = "a filter, such as 'is=class' or 'modifier=static'";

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

            Kind.Filters or Kind.FilterChain or Kind.Filter or Kind.FilterLine or Kind.SelectorItem => AFilter,
            Kind.Subjects => "a kind or a name, such as 'class' or 'Contoso.Domain.*'",
            Kind.SymbolTest or Kind.SymbolAlt => "a value, such as a kind, a name or 'any(System.Exception)'",
            Kind.Occurrence => "what the effect flags: 'reference', 'conversion', 'value', 'nameof', 'string_content', 'counterpart', or a part of a declaration such as 'attribute', 'modifier', 'name_suffix=', 'file', 'base', 'type' or 'return'",
            Kind.Part => "a part of a declaration: 'attribute', 'modifier', 'access', a name test such as 'name_suffix \"Async\"', 'file', 'base', 'type' or 'return'",
            Kind.EffectBlock => "the clauses, one per line, indented on the lines below",
            Kind.Clause or Kind.ClauseWord => "a clause: 'on', 'inside', 'not inside', 'via', 'not via', 'of' or 'where'",
            Kind.File => "'namespace', 'alias', 'rule', 'selector', 'typeset', 'prelude', 'target', 'framework', 'package' or 'assembly'",
            Kind.Item => "'alias', 'rule', 'selector', 'typeset', 'prelude', 'target', 'framework', 'package' or 'assembly'",
            Kind.Setting => "a setting",
            Kind.Severity => "error, warning, info or hidden",
            Kind.FixAction => "a fix action ('substitute', 'add', 'remove' or 'custom')",
            Kind.FixPlace => "'to member', 'to type', 'from member' or 'from type'",
            Kind.Template => "a new name in quotes, C# between backticks, or a code block",
            Kind.Modifier => "'modifier=' or 'access='",
            Kind.Capitalization => "pascal_case, camel_case, all_upper, all_lower or first_word_upper",
            Kind.Facet => "'name_prefix=', 'name_suffix=', 'name_word=' or 'name_case='",
            Kind.Literals => "a string, as in \"Async\"",
            Kind.PatternPart => "a name",

            Position.Header_QualifiedName => "the rule set's namespace",
            Position.Header_Version_Integer or Position.Header_Version_Integer2 => "a version number",
            Position.Alias_Identifier => "an alias name",
            Position.Alias_Equals => "'=', as in 'alias Mvc = Microsoft.AspNetCore.Mvc'",
            Position.Alias_QualifiedName => "the full name of a namespace or type",
            Position.Selector_Identifier => "a selector name",
            Position.Selector_Choice => "'=' and the selector's filters, or its filters indented on the lines below",
            Position.Typeset_Identifier => "a typeset name",
            Position.Typeset_Equals => "'=' and the typeset's types, as in 'typeset DataAccess = any(System.Data.IDbConnection)'",
            Position.Target_String => "a target framework",
            Position.Framework_String => "a shared framework, as in \"Microsoft.AspNetCore.App\"",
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
            Position.FixAction_Identifier => "a method name",
            Position.FixAction_Attribute => "'attribute=', as in 'remove attribute=System.Obsolete'",
            Position.FixAction_Add_Template => "C# between backticks, as in 'add `[System.Obsolete]`'",
            Position.Filter_Identifier => "a method name",
            Position.Filter_Literals or Position.Part_Literals or Position.FileName_String => "a file name, as in \"{name}.cs\"",
            Position.Filter_Equals_Parameters => "a parameter list, as in '(.., string, ..)'",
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
            // A test nested too deep has no hint: the word it stopped at isn't the mistake.
            if (error.Path.Count == 0 || error.TooDeep)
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
            if (TokenBefore(error) is { Text: "add" or "remove" } fixVerb && word is { } keyword && OldFixKeyword(keyword) is { } fixKey)
            {
                // The earlier 'add static' and 'remove public': a fix action writes what it adds or removes as the filter that tests it.
                report = report.With(report.Span, $"{report.Message}; write '{fixVerb.Text} {fixKey}={keyword}'");
            }
            else if (word == "$")
            {
                report = report.With(report.Span, $"{report.Message}; a type variable such as '$T' stands for a type argument, as in 'IHandler<$T>'");
            }
            else if (error.At is Position.Facet_Name_Equals or Position.Facet_NamePrefix_Equals or Position.Facet_NameSuffix_Equals or Position.Facet_NameWord_Equals or Position.Facet_NameCase_Equals
                    or Position.Filter_Modifier_Equals or Position.Filter_Access_Equals or Position.Filter_File_Equals or Position.Filter_Is_Equals or Position.Filter_Attribute_Equals
                    or Position.Filter_Return_Equals or Position.Filter_Type_Equals or Position.Filter_Base_Equals or Position.Filter_DeclaredIn_Equals or Position.Filter_Parameters_Equals or Position.Filter_Custom_Equals
                    or Position.FileName_Equals or Position.Package_Equals or Position.PreludeAssembly_Equals
                && TokenBefore(error) is { } key)
            {
                var value = key.Text switch
                {
                    "name_case" => "pascal_case",
                    "file" => "\"{name}.cs\"",
                    "version" => "\"8.0.0\"",
                    "assembly" => "\"Contoso.Clocks\"",
                    "modifier" => "static",
                    "access" => "public",
                    "is" => "class",
                    "attribute" => "System.Obsolete",
                    "return" => "bool",
                    "type" => "bool",
                    "base" => "System.Exception",
                    "declared_in" => "Contoso.Domain",
                    "parameters" => "(.., string)",
                    "custom" => "InAsyncCode",
                    _ => "\"Async\"",
                };
                report = report.With(report.Span, $"{report.Message}; write '{key.Text}=' and the value, with nothing between, as in '{key.Text}={value}'");
            }
            else if (report.Found == "an indented line" && error.Path.Any(n => n.Kind is Kind.Where or Kind.FilterLine))
            {
                // A line of filters takes no lines under it: the lines that each hold are its siblings.
                report = report.With(report.Span, error.Path.Any(n => n.Kind == Kind.Where)
                    ? "A 'where' line has no lines under it; for more filters, write them on this line or on a second 'where' line"
                    : "A selector's line of filters has no lines under it; put these filters on this line, or on a line of their own at its indentation");
            }
            else if (error.At is Position.Effect_Occurrence or Position.Occurrence_Choice && report.Found == "the end of the line"
                && error.Path.LastOrDefault(n => n.Kind == Kind.Effect) is { } effect && TreeReading.FirstLeaf(effect)?.Token.Text is { } verb)
            {
                report = report.With(report.Span, verb == "require"
                    ? "A 'require' needs the part each declaration must have on its line, as in 'require modifier sealed', with 'on class' under it"
                    : "A 'forbid' needs what it forbids on its line, as in 'forbid reference System.Console'; to forbid every reference in a place, write 'forbid reference any' with 'inside Contoso.Domain' under it");
            }
            else if (AfterBareOccurrence(error) is { } bareOccurrence && report.Found != "the end of the line")
            {
                // The operand may be left out, so the parser expects the end of the line.
                report = report.With(report.Span, word switch
                {
                    "nameof" => $"'nameof' takes the place of '{bareOccurrence}'; write 'forbid nameof', and after it the symbol it names, as in 'forbid nameof Contoso.Order'",
                    _ when bareOccurrence == "nameof" && report.Found == "'('" => "The symbol a 'nameof' names goes after it without parentheses, as in 'forbid nameof Contoso.Order'",
                    "where" => "'where' starts a line of its own, indented under the verb to filter the occurrence",
                    "on" or "inside" or "via" or "of" => $"'{word}' starts a clause, so it goes on a line of its own, indented under the verb",
                    _ => $"Expected a kind or a name after '{bareOccurrence}', such as 'class' or 'Contoso.Domain.*', or the end of the line, found {report.Found}",
                });
            }
            else if (word is "reference" or "conversion" or "value" or "nameof" && error.Path.Any(n => n.Kind == Kind.EffectBlock))
            {
                // Under a verb alone on its line, the verb's error says where the occurrence goes.
                report = error.Path.LastOrDefault(n => n.Kind == Kind.Effect)?.First(Kind.Occurrence) is { } occurrence && !Broken(occurrence)
                    ? report.With(report.Span, "An effect has one occurrence, on the verb's line; for several checks under one ID, use 'case' blocks")
                    : null;
            }
            else if (word == "or" && AfterPart(error))
            {
                report = report.With(report.Span, $"{report.Message}; {OrAfterPart(error)}");
            }
            else if (word is "on" or "inside" or "via" or "of" or "where" && AfterPart(error) && OccurrenceWord(error) == "counterpart")
            {
                report = report.With(report.Span, word == "where"
                    ? "'where' starts a line of its own, indented under the verb to filter the counterpart"
                    : $"'{word}' starts a clause, so it goes on a line of its own, indented under the verb");
            }
            else if (word != null && report.Found != "the end of the line" && AfterPart(error) && OccurrenceWord(error) == "counterpart")
            {
                report = report.With(report.Span, $"{report.Message}; a counterpart's type stands alone on the verb's line, and 'of $T' goes on a line under it");
            }
            else if (word != null && report.Found != "the end of the line" && AfterPart(error))
            {
                report = report.With(report.Span, $"{report.Message}; the part an effect flags stands alone on the verb's line, so test its declaration on a line under it, as in 'on class'");
            }
            else if (word is "on" or "inside" or "via" or "of" or "where" && report.Found != "the end of the line" && !InTests(error) && error.Path.Any(n => n.Kind == Kind.Clause))
            {
                // A clause word after a clause's subjects, or on a line under a clause: each clause is a line of its own under the verb.
                report = report.With(report.Span, word == "where"
                    ? "'where' starts a line of its own, indented under the clause it filters, or under the verb to filter the occurrence"
                    : $"'{word}' is a clause, so it goes on a line of its own, indented under the verb");
            }
            else if (word != null && Kinds.Contains(word) && report.Message.StartsWith("Expected a clause", System.StringComparison.Ordinal)
                && error.Path.LastOrDefault(n => n.Kind == Kind.Effect)?.First(Kind.Occurrence) is { } flagged)
            {
                var clause = TreeReading.FirstLeaf(flagged)?.Token.Text is "reference" or "conversion" or "value" or "nameof" ? "inside" : "on";
                report = report.With(report.Span, $"{report.Message}; a kind goes after a clause word, as in '{clause} {word}'");
            }
            else if (word is "on" or "inside" or "via" or "where" && InTests(error))
            {
                report = report.With(report.Span, ClauseInTests(word, error));
            }
            else if (TokenBefore(error) is { Text: "not" } not && error.At is Position.SymbolAlt_Not_OpenParen
                && error.Path.LastOrDefault(n => n.Kind == Kind.Clause) is { } notClause && TreeReading.Leaves(notClause).Select(l => l.Token).FirstOrDefault(t => t.Text is "inside" or "via") is { } clauseWord
                && clauseWord.Span.End <= not.Span.Start)
            {
                report = report.With(TextSpan.FromBounds(clauseWord.Span.Start, not.Span.End), $"'{clauseWord.Text} not' holds almost everywhere; for \"not {clauseWord.Text} a D\", write 'not {clauseWord.Text} D'");
            }
            else if (word != null && Misread(word, error) is { } hint)
            {
                report = report.With(report.Span, $"{report.Message}; {hint}");
            }
            else if (error.At == Position.Parameter_Choice && report.Found != "the end of the line")
            {
                report = report.With(report.Span, $"{report.Message}; a parameter list holds type tests and '..', as in 'Join(.., char, ..)'");
            }
            else if (error.At == Position.Occurrence_Choice && report.Found.StartsWith("identifier '", System.StringComparison.Ordinal))
            {
                report = report.With(report.Span, $"{report.Message}; to report where a symbol is used, write 'reference' before it, as in 'forbid reference System.Console'");
            }
            else if (SpaceInValue(error) is { } spaced)
            {
                report = report.With(TextSpan.FromBounds(spaced.Start, error.Span.End), $"A value has no spaces; for a type or its subtypes, write 'any({spaced.Operand})'");
            }
            else if (BareWordAsFilter(error, report) is { } bare)
            {
                report = report.With(report.Span, bare switch
                {
                    "static" or "abstract" or "sealed" or "virtual" or "override" or "async" or "readonly" or "partial" or "const" => $"A filter is 'key=value', or a selector's name; for a keyword the declaration writes, write 'modifier={bare}'",
                    "public" or "internal" or "protected" or "private" or "private_protected" or "protected_internal" => $"A filter is 'key=value', or a selector's name; for an accessibility, write 'access={bare}'",
                    _ => $"A filter is 'key=value', or a selector's name; for a kind, write 'is={bare}'",
                });
            }
            else if (NotBeforeFilter(error))
            {
                report = report.With(report.Span, $"{report.Message}; 'not' goes before 'inside', 'via' or 'where'; to negate a filter, write it after 'where', as in 'where not modifier=static'");
            }
            else if (AfterSubjects(error) && word != null && ClauseOf(error) is { } placeClause && word is not ("or" or "not"))
            {
                report = report.With(report.Span, $"{report.Message}; '{placeClause}' takes a kind or a name; filters go after 'where', on a line of their own indented under it");
            }
            else if (word != null && report.Found != "the end of the line"
                && (error.At == Position.Selector_SelectorBlock2
                    || (error.Node.Kind == Kind.Error && error.Path.Count > 0 && error.Path[error.Path.Count - 1] is { Kind: Kind.Selector } selector
                        && TreeReading.Leaves(selector).Any(l => l.Token.Text == "=" && l.Token.Span.End <= error.Span.Start))))
            {
                report = report.With(report.Span, $"{report.Message}; a selector written with '=' has its filters on that line; to write them on lines of their own, leave out the '=' and indent them under the selector's name");
            }
        }

        /// <summary>
        /// The word written where a filter goes, as in 'where Controller' or 'where class', or
        /// after a selector's name: what follows 'is=' in the error. Null in any other place.
        /// </summary>
        private static string? BareWordAsFilter(Diagnostic error, Diagnostic report)
        {
            if (report.Found == "the end of the line" || FoundWord(report.Found) is not { } word || !(char.IsLetter(word[0]) || word[0] is '_' or '*'))
            {
                return null;
            }

            var inFilters = error.At is Position.Where_Filters or Position.Filters_FilterChain or Position.Selector_Filters or Position.SelectorBlock_Indent_SelectorItem
                or Position.SelectorBlock_Newline_SelectorItem
                || (error.Path.Count > 0 && error.Path[error.Path.Count - 1].Kind is Kind.Filters or Kind.Where or Kind.FilterLine or Kind.SelectorItem && error.Node.Kind == Kind.Error
                    && TokenBefore(error) is not { Text: "=" });
            if (!inFilters || word is "on" or "inside" or "via" or "where" or "or" or "example" or "nonexample")
            {
                return null;
            }

            // The rest of a dotted name, as written.
            var tokens = TreeReading.Leaves(error.Node).Select(l => l.Token).TakeWhile(t => t.Kind is TokenKind.Identifier or TokenKind.Keyword or TokenKind.Punctuation && t.Text is not ("|" or "=")).ToList();
            var written = tokens.Count > 0 && tokens[0].Text == word ? string.Concat(tokens.TakeWhile((t, i) => i == 0 || t.Span.Start == tokens[i - 1].Span.End).Select(t => t.Text)) : word;
            return written;
        }

        /// <summary>
        /// A value written with a space, as in 'return=any System.Threading.Tasks.Task': the start of
        /// the value and what follows the space. Null in any other place.
        /// </summary>
        private static (int Start, string Operand)? SpaceInValue(Diagnostic error)
        {
            if (TokenBefore(error) is not { Text: "any" or "base" or "not" or "declared_in" } function || error.At is not (Position.SymbolAlt_Base_OpenParen or Position.SymbolAlt_Not_OpenParen or Position.SymbolAlt_DeclaredIn_OpenParen) && function.Text != "any")
            {
                return null;
            }

            var tokens = TreeReading.Leaves(error.Node).Select(l => l.Token).Where(t => t.Kind is TokenKind.Identifier || t.Text == ".").ToList();
            if (tokens.Count == 0 || tokens[0].Kind != TokenKind.Identifier)
            {
                return null;
            }

            var operand = string.Concat(tokens.TakeWhile((t, i) => i == 0 || t.Span.Start == tokens[i - 1].Span.End).Select(t => t.Text));
            return (function.Span.Start, operand);
        }

        /// <summary>
        /// What to write for alternatives of the part on the verb's line, when `or` follows it:
        /// `|` for a part that takes alternatives, a `case` for each for a part that takes one value.
        /// </summary>
        private static string OrAfterPart(Diagnostic error)
        {
            var key = error.Path[error.Path.Count - 1].First(Kind.Occurrence) is { } occurrence ? TreeReading.FirstLeaf(occurrence)?.Token.Text : null;
            return key switch
            {
                "attribute" or "modifier" or "access" or "file" => $"'{key}' on the verb's line takes one value; for several, use a 'case' for each",
                "base" or "type" or "return" => $"a part's alternatives are joined with '|', as in '{key} System.IDisposable|System.IAsyncDisposable'",
                _ => "a part's alternatives are joined with '|', as in 'name_suffix=\"Async\"|\"Task\"'",
            };
        }

        /// <summary>The first word of the occurrence of the effect a parser's error stands in; null outside one.</summary>
        private static string? OccurrenceWord(Diagnostic error) =>
            error.Path.LastOrDefault(n => n.Kind == Kind.Effect)?.First(Kind.Occurrence) is { } occurrence ? TreeReading.FirstLeaf(occurrence)?.Token.Text : null;

        /// <summary>Whether a parser's error follows a part of a declaration on the verb's line, as in 'forbid modifier static class'.</summary>
        private static bool AfterPart(Diagnostic error) =>
            error.Node.Kind == Kind.Error && error.Path.Count > 0
            && error.Path[error.Path.Count - 1] is { Kind: Kind.Effect } effect
            && effect.First(Kind.Occurrence) is { } occurrence
            && occurrence.Span.End <= error.Span.Start
            && TreeReading.FirstLeaf(occurrence)?.Token is not { Kind: TokenKind.Keyword, Text: "reference" or "conversion" or "value" or "nameof" };

        /// <summary>
        /// The 'reference', 'value' or 'nameof' a parser's error comes right after on the verb's line, where
        /// its operand goes, as in 'forbid reference inside class'; null in any other place.
        /// </summary>
        private static string? AfterBareOccurrence(Diagnostic error) =>
            error.Node.Kind == Kind.Error && error.Path.Count > 0
            && error.Path[error.Path.Count - 1] is { Kind: Kind.Effect } effect
            && effect.First(Kind.Occurrence) is { } occurrence
            && occurrence.Span.End <= error.Span.Start
            && TreeReading.Leaves(occurrence).Select(l => l.Token).ToList() is { Count: 1 } tokens
            && tokens[0] is { Kind: TokenKind.Keyword, Text: "reference" or "value" or "nameof" } word
                ? word.Text
                : null;

        /// <summary>Whether the parser stopped partway through a node.</summary>
        private static bool Broken(Node node) => node.ErrorAtEnd() != null || node.Kind == Kind.Error || node.Children.OfType<Node>().Any(c => c.Kind == Kind.Error);

        /// <summary>The word a syntax error found, without its quotes: a keyword's, a punctuation's or an identifier's text. Null for any other token.</summary>
        private static string? FoundWord(string found)
        {
            if (found.StartsWith("identifier '", System.StringComparison.Ordinal))
            {
                return found.Substring("identifier '".Length).TrimEnd('\'');
            }

            return found.Length > 2 && found[0] == '\'' && found[found.Length - 1] == '\'' ? found.Substring(1, found.Length - 2) : null;
        }

        /// <summary>The key a modifier or access keyword goes after, as in 'modifier' for 'static'; null for any other word.</summary>
        private static string? OldFixKeyword(string word) => word switch
        {
            "static" or "abstract" or "sealed" or "virtual" or "override" or "async" or "readonly" or "partial" or "const" => "modifier",
            "public" or "internal" or "protected" or "private" or "private_protected" or "protected_internal" => "access",
            _ => null,
        };

        /// <summary>The kinds of symbol a clause or 'is=' names.</summary>
        private static readonly System.Collections.Immutable.ImmutableHashSet<string> Kinds = System.Collections.Immutable.ImmutableHashSet.Create(
            "namespace", "type", "class", "struct", "interface", "record", "enum", "delegate", "nested", "member", "method", "constructor",
            "property", "field", "event", "parameter", "type_parameter", "local_function", "local");

        /// <summary>Whether a parser's error stands among a line's filters, where a filter or the end of the line goes.</summary>
        private static bool InTests(Diagnostic error) =>
            error.Path.Any(n => n.Kind is Kind.Filters or Kind.FilterLine or Kind.SelectorBlock or Kind.Selector or Kind.Filter or Kind.SymbolTest);

        /// <summary>Whether a parser's error follows the subjects on a clause's line, where only 'or' or the end of the line may follow.</summary>
        private static bool AfterSubjects(Diagnostic error) =>
            !RightAfterClauseWord(error)
            && (error.At is Position.Subjects_Or or Position.Clause_WhereBlock
                || (error.Path.Count > 0 && error.Path[error.Path.Count - 1].Kind is Kind.Subjects or Kind.Clause && error.Node.Kind == Kind.Error));

        /// <summary>Whether a parser's error follows a clause line's 'not', where a clause word goes.</summary>
        private static bool NotBeforeFilter(Diagnostic error) =>
            error.Path.LastOrDefault(n => n.Kind == Kind.Clause) is { } clause
            && TreeReading.Leaves(clause)
                .Select(leaf => leaf.Token)
                .Where(token => token.Kind is not (TokenKind.Newline or TokenKind.Indent or TokenKind.Dedent) && token.Span.End <= error.Span.Start)
                .ToList() is { Count: 1 } before && before[0].Text == "not";

        /// <summary>The clause word of the 'on', 'inside' or 'via' clause a parser's error stands in; null in any other place.</summary>
        private static string? ClauseOf(Diagnostic error) =>
            error.Path.LastOrDefault(n => n.Kind == Kind.Clause) is { } clause
            && TreeReading.Leaves(clause).Select(l => l.Token.Text).FirstOrDefault(t => t is "on" or "inside" or "via") is { } word
                ? word
                : null;

        /// <summary>Whether a parser's error comes right after a clause word, where the clause's first test goes.</summary>
        private static bool RightAfterClauseWord(Diagnostic error) =>
            error.Path.LastOrDefault(n => n.Kind == Kind.Clause) is { } clause
            && TreeReading.Leaves(clause)
                .Select(leaf => leaf.Token)
                .Where(token => token.Kind is not (TokenKind.Newline or TokenKind.Indent or TokenKind.Dedent) && token.Span.End <= error.Span.Start)
                .LastOrDefault() is { Text: "on" or "inside" or "via" or "of" };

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
                    ? $"'{word}' is a clause of an effect, and a selector tests a symbol on its own; to test the declarations around it, write 'declared_in=', as in 'declared_in=Contoso.Domain'"
                    : $"'{word}' is a clause of an effect, and a selector tests a symbol on its own";
            }

            var clause = $"'{word}' is a clause, so it goes on a line of its own, indented under the verb";
            return word is "inside" or "on" ? $"{clause}; to test the declarations around a symbol, write 'declared_in='" : clause;
        }

        /// <summary>
        /// A hint for a word of the language found where it reads as something else; null when
        /// nothing more needs saying.
        /// </summary>
        private static string? Misread(string word, Diagnostic error) => word switch
        {
            "declared_in" when error.Path.Any(n => n.Kind is Kind.Effect or Kind.Clause) && !InTests(error) => "'declared_in=' tests the declarations around a symbol, after 'where'; for where an occurrence is written, write 'inside X'",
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

            if (first is { Kind: TokenKind.Keyword, Text: "on" or "inside" or "via" or "of" or "where" } clause)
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
                    return error.Expecting("a fix action ('substitute', 'add', 'remove' or 'custom')");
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
                { Kind: Kind.Header } => error.With(first.Span, $"Expected 'alias', 'rule', 'selector', 'typeset', 'prelude', 'target', 'framework', 'package' or 'assembly', found '{first.Text}'"),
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

            /// <summary>The typesets that parsed as typesets, with those the parser stopped in.</summary>
            public IReadOnlyList<TypesetSyntax> Typesets => ItemNodes(Kind.Typeset).Select(n => new TypesetSyntax(n)).ToList();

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

        /// <summary>Effect ::= ( 'forbid' | 'require' ) Occurrence EffectBlock?</summary>
        public sealed partial class EffectSyntax
        {
            /// <summary>The verb's token: 'forbid' or 'require'.</summary>
            public Token Verb => TreeReading.FirstToken(Node);

            /// <summary>
            /// The effect's indented lines in order: the clauses, and the tests that narrow the
            /// occurrence. A line the parser couldn't read is the Error node in its
            /// place, and a line it read out of place is the Misplaced node; their errors are
            /// already reported.
            /// </summary>
            public IReadOnlyList<EffectBlockLine> Lines => EffectBlock?.Lines ?? System.Array.Empty<EffectBlockLine>();
        }

        /// <summary>Selector ::= 'selector' Identifier ( '=' Filters SelectorBlock? | SelectorBlock )</summary>
        public sealed partial class SelectorSyntax
        {
            /// <summary>Whether the selector's filters are on its own line, after '='.</summary>
            public bool OneLine => Node.Find("'='") != null;

            /// <summary>
            /// The lines of the selector's filters, joined by AND: the block's lines that aren't
            /// examples. A line the parser couldn't read, or read out of place, is null; its error
            /// is already reported. For a one-line selector, the lines under it are examples only.
            /// </summary>
            public IReadOnlyList<FilterLineSyntax?> FilterLines
            {
                get
                {
                    var lines = new List<FilterLineSyntax?>();
                    foreach (var blockLine in SelectorBlock?.Lines ?? System.Array.Empty<SelectorBlockLine>())
                    {
                        switch (blockLine.Value)
                        {
                            case SelectorItemSyntax { Choice: FilterLineSyntax line }:
                                lines.Add(line.Node.ErrorAtEnd() == null && !TreeReading.Failed(line.Node) ? line : null);
                                break;

                            // An example that didn't parse isn't a filter.
                            case ErrorSyntax error when !StartsExample(error.Node):
                                lines.Add(null);
                                break;
                            case MisplacedSyntax misplaced when misplaced.Line.Value is not ExampleSyntax:
                                lines.Add(null);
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

        /// <summary>Typeset ::= 'typeset' Identifier '=' SymbolTest TypesetBlock?</summary>
        public sealed partial class TypesetSyntax
        {
            /// <summary>The typeset's examples, in order: its <c>example</c> and <c>nonexample</c> lines that parsed.</summary>
            public IReadOnlyList<ExampleSyntax> Examples =>
                (TypesetBlock?.Lines ?? System.Array.Empty<TypesetBlockLine>())
                    .Select(l => l.Value is TypesetItemSyntax { Choice: ExampleSyntax example } && example.Node.ErrorAtEnd() == null ? example : null)
                    .OfType<ExampleSyntax>()
                    .ToList();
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

        /// <summary>TypeArgument ::= '..' | SymbolTest</summary>
        public sealed partial class TypeArgumentSyntax
        {
            public override string ToString() => Choice?.Value switch
            {
                SymbolTestSyntax test => test.ToString(),
                AnyTypeArgumentsTypeArgumentSyntax => "..",
                _ => "",
            };
        }

        /// <summary>A symbol test as written, its alternatives joined by '|': <c>any(System.Exception)|class</c>.</summary>
        public sealed partial class SymbolTestSyntax
        {
            public override string ToString() => string.Join("|", SymbolAlts);
        }

        public sealed partial class SymbolAltSyntax
        {
            public override string ToString() => Choice?.Value switch
            {
                AnySymbolSymbolAltSyntax { SymbolTest: null } => "any",
                AnySymbolSymbolAltSyntax any => $"any({any.SymbolTest})",
                BaseSymbolSymbolAltSyntax @base => $"base({@base.SymbolTest})",
                NotSymbolSymbolAltSyntax not => $"not({not.SymbolTest})",
                DeclaredInSymbolSymbolAltSyntax declaredIn => $"declared_in({declaredIn.SymbolTest})",
                VariableSymbolSymbolAltSyntax variable => "$" + variable.Identifier?.Text,
                ExpressionSymbolSymbolAltSyntax => "expression",
                NameTestSyntax name => name.Pattern?.ToString() ?? "",
                _ => Node.Words(),
            };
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
