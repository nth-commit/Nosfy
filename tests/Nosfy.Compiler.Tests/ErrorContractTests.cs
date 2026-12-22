using System.Linq;
using Nosfy.Compiler.Language;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// The error contract in docs/errors.md: one error per mistake, a span
    /// that points at it, and a tree for the rest of the file.
    /// </summary>
    public class ErrorContractTests
    {
        [Fact]
        public void A_broken_line_becomes_an_error_node_and_the_next_rule_still_parses()
        {
            const string text =
                "rule BAD1 \"First\"\n" +
                "    forbid reference System.Console ,\n" +
                "    example ```\n" +
                "        class C { }\n" +
                "        ```\n" +
                "rule BAD2 \"Second\"\n" +
                "    forbid reference System.Console\n";

            var result = Parser.Parse(text);

            Assert.Equal(new[] { "NOSFY001 2:37 ',' Expected the end of the line, found ','" }, Describe(text, result));
            var first = result.File.Rules[0].RuleBody!;
            Assert.Contains(first.Effect!.Node.Children, c => c is NosfyGrammar.Node { Kind: NosfyGrammar.Kind.Error });
            Assert.Single(first.Examples);
            Assert.Equal("BAD2", result.File.Rules[1].Identifier!.Text);
        }

        [Fact]
        public void A_broken_condition_line_keeps_the_lines_around_it()
        {
            const string text =
                "rule BAD1 \"Title\"\n" +
                "    forbid reference System.Console\n" +
                "        where is=System.Console\n" +
                "        where ,\n" +
                "        where not modifier=abstract\n";

            var result = Parser.Parse(text);

            Assert.Equal(new[] { "NOSFY001 4:15 ',' Expected a filter, such as 'is=class' or 'modifier=static', found ','" }, Describe(text, result));
            Assert.Equal("reference(System.Console); where(is=System.Console); where(error); where(not(modifier=abstract))", ParserTests.Show(result.File.Rules[0].RuleBody!.Effect!));
        }

        [Fact]
        public void A_broken_filter_line_keeps_the_other_lines()
        {
            const string text =
                "selector Data\n" +
                "    is=any(DbContext)\n" +
                "    is=any(,)\n" +
                "    is=any(System.Data.IDbConnection)\n";

            var result = Parser.Parse(text);

            Assert.Single(result.Diagnostics);
            Assert.Equal("is=any(DbContext); error; is=any(System.Data.IDbConnection)", ParserTests.Show(result.File.Selectors[0].FilterLines));
        }

        [Theory]
        [InlineData("rule BAD1 \"Title\"\n    forbid reference System.Console\n        inside\n", "NOSFY001 3:15 '' Expected a kind or a name, such as 'class' or 'Contoso.Domain.*', found the end of the line")]
        [InlineData("rule BAD1\n    forbid reference System.Console\n", "NOSFY001 1:10 '' Expected a rule title, found the end of the line")]
        [InlineData("rule BAD1 \"Title\"\n    forbid reference System.\n", "NOSFY001 2:29 '' Expected a name, found the end of the line")]
        public void A_missing_token_is_reported_after_the_token_before_it(string rules, string expected)
        {
            var text = rules;

            Assert.Equal(new[] { expected }, Describe(text, Parser.Parse(text)));
        }

        [Fact]
        public void An_unexpected_token_is_reported_on_that_token()
        {
            var text = "rule BAD1 \"Title\" extra\n    forbid reference System.Console\n";

            Assert.Equal(new[] { "NOSFY001 1:19 'extra' Expected the end of the line, found identifier 'extra'" }, Describe(text, Parser.Parse(text)));
        }

        [Theory]
        [InlineData("    forbid reference System.Cons#ole\n", "NOSFY001 2:33 '#' Unexpected character '#'")]
        [InlineData("    forbid reference System.Console\n   example ```\n        class C { }\n        ```\n", "NOSFY001 3:4 'example' This line's indentation matches no enclosing line")]
        [InlineData("    forbid reference System.Console\n    example ```class C { }```\n", "NOSFY001 3:13 '```' A code block's opening ``` ends its line; the code starts on the next line")]
        [InlineData("    forbid reference System.Console\n\tsevere\n", "NOSFY001 3:1 '\t' Indent with spaces, not tabs")]
        [InlineData("    forbid reference System.Console \"open\n", "NOSFY001 2:37 '\"open' Unterminated string")]
        public void A_lexical_error_is_reported_once_and_the_rest_of_the_file_parses(string body, string expected)
        {
            var text = "rule BAD1 \"First\"\n" + body + "rule OK2 \"Second\"\n    forbid reference System.Console\n";

            var result = Parser.Parse(text);

            Assert.Equal(new[] { expected }, Describe(text, result));
            Assert.Equal(new[] { "BAD1", "OK2" }, result.File.Rules.Select(r => r.Identifier!.Text));
        }

        [Theory]
        [InlineData("    forbid reference System.Console /* open\n", "NOSFY001 2:37 '/*' Unterminated comment")]
        [InlineData("    message \"a\\qb\"\n    forbid reference System.Console\n", "NOSFY001 2:15 '\\q' Invalid escape sequence '\\q'")]
        [InlineData("    forbid reference System.Cons#%ole\n", "NOSFY001 2:33 '#%' Unexpected characters '#%'")]
        [InlineData("    require base Contoso.IHandler<$ T>\n        on class\n", "NOSFY001 2:35 '$' '$' starts a type variable, and its name follows with nothing between, as in 'IHandler<$T>'")]
        [InlineData("    forbid reference @ System.Console\n", "NOSFY001 2:22 '@' Expected an identifier after '@'")]
        [InlineData("    forbid reference System.Console\n    example ```python\n        x\n        ```\n", "NOSFY001 3:16 'python' Unexpected code block language 'python'; use csharp or cs")]
        [InlineData("    forbid reference System.Console\n    example ```\n        class C { }\n", "NOSFY001 3:13 '```' Unterminated code block; close it with ``` on a line of its own")]
        [InlineData("    forbid reference System.Console\n    example ```", "NOSFY001 3:13 '```' Unterminated code block")]
        [InlineData("  rule BAD1 \"Title\"\n", "NOSFY001 1:3 'rule' The first line must not be indented")]
        public void Each_lexical_error_names_the_mistake(string rules, string expected)
        {
            var text = rules.StartsWith("  rule", System.StringComparison.Ordinal) ? rules : "rule BAD1 \"Title\"\n" + rules;

            Assert.Equal(expected, Describe(text, Parser.Parse(text)).First());
        }

        [Fact]
        public void A_file_without_a_header_parses()
        {
            const string text = "rule OK1 \"Title\"\n    forbid reference System.Console\n";

            var result = Parser.Parse(text);

            Assert.Empty(Describe(text, result));
            Assert.Null(result.File.Header);
            Assert.Equal("OK1", Assert.Single(result.File.Rules).Identifier!.Text);
        }

        [Fact]
        public void A_broken_first_line_is_one_error_and_the_rules_still_parse()
        {
            const string text = "ruleset Contoso\nrule BAD1 \"Title\"\n    forbid reference System.Console\n";

            var result = Parser.Parse(text);

            Assert.Equal(new[] { "NOSFY001 1:1 'ruleset' Expected 'namespace', 'alias', 'rule', 'selector', 'typeset', 'prelude', 'target', 'framework', 'package' or 'assembly', found identifier 'ruleset'" }, Describe(text, result));
            Assert.Equal("BAD1", Assert.Single(result.File.Rules).Identifier!.Text);
        }

        [Fact]
        public void A_misspelled_effect_is_one_error()
        {
            var text = "rule BAD1 \"Title\"\n    frobid reference System.Console\n";

            var message = Assert.Single(Describe(text, Parser.Parse(text)));
            Assert.StartsWith("NOSFY001 2:5 'frobid' Expected a setting, an effect", message);
            Assert.EndsWith("found identifier 'frobid'", message);
        }

        [Fact]
        public void A_line_in_the_wrong_place_is_reported_only_when_it_parses()
        {
            var misplaced = "rule BAD1 \"Title\"\n    forbid reference System.Console\n    severity error\n";
            var broken = "rule BAD1 \"Title\"\n    forbid reference System.Console\n    severity ,\n";

            Assert.Equal(new[] { "NOSFY001 3:5 'severity' Settings come before the effect" }, Describe(misplaced, ParserTests.SyntaxErrors(misplaced)));
            Assert.Equal(new[] { "NOSFY001 3:14 ',' Expected error, warning, info or hidden, found ','" }, Describe(broken, Parser.Parse(broken)));
        }

        [Theory]
        [InlineData(
            "selector S\n    example ```\n        class [|C|] { }\n        ```\n",
            "NOSFY001 2:5 '' Expected '=' and a filter, as in 'selector Handler = is=class', or lines of filters indented under the selector")]
        [InlineData(
            "rule BAD1 \"Title\"\n    forbid reference System.Console\nnamespace Contoso\n",
            "NOSFY001 3:1 'namespace' Expected 'alias', 'rule', 'selector', 'typeset', 'prelude', 'target', 'framework', 'package' or 'assembly', found 'namespace'")]
        public void A_selectors_or_files_line_out_of_place_is_one_error(string text, string expected)
        {
            Assert.Equal(new[] { expected }, Describe(text, ParserTests.SyntaxErrors(text)));
        }

        [Fact]
        public void An_alias_may_follow_other_items()
        {
            var text = "prelude\nalias Io = System.IO\n";

            Assert.Equal(
                new[] { "NOSFY001 1:8 '' Expected a code block, found the end of the line" },
                Describe(text, ParserTests.SyntaxErrors(text)));
        }

        [Fact]
        public void A_line_the_lexer_couldnt_read_gets_no_order_errors()
        {
            var text = "namespace Contoso.Broken\nrule BAD1 \"Title\"\n    forbid reference System.Console\n    severity error ~\nalias Io = System ~\n";

            Assert.Equal(
                new[] { "NOSFY001 4:20 '~' Unexpected character '~'", "NOSFY001 5:19 '~' Unexpected character '~'" },
                Describe(text, NosfyGenerator.Compile("Test.nosfy", text).Diagnostics));
        }

        [Fact]
        public void Syntax_and_definition_errors_are_reported_together()
        {
            var text =
                "namespace Contoso.Broken\n" +
                "rule BAD1 \"First\"\n" +
                "    forbid reference System.Cons#ole\n" +
                "rule BAD2 \"Second\"\n" +
                "    message \"{nope} is used\"\n" +
                "    forbid reference System.Console\n";

            var result = NosfyGenerator.Compile("Test.nosfy", text);

            Assert.Null(result.RuleSet);
            Assert.Equal(new[] { "NOSFY001", "NOSFY003" }, result.Diagnostics.Select(d => d.Descriptor.Id));
            Assert.Contains("{nope}", result.Diagnostics[1].Message);
        }

        /// <summary>A rule line with a syntax error doesn't also report its malformed ID.</summary>
        [Fact]
        public void A_line_with_a_syntax_error_gets_no_semantic_error()
        {
            var text = "namespace Contoso.Broken\n" + "rule bad1\n    forbid reference System.Console\n";

            var result = NosfyGenerator.Compile("Test.nosfy", text);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal("NOSFY001", diagnostic.Descriptor.Id);
            Assert.StartsWith("Expected a rule title", diagnostic.Message);
        }

        /// <summary>A malformed rule ID on a line that parses is a semantic error.</summary>
        [Fact]
        public void A_malformed_rule_id_is_a_semantic_error()
        {
            var text = "namespace Contoso.Broken\n" + "rule bad1 \"Title\"\n    forbid reference System.Console\n";

            var result = NosfyGenerator.Compile("Test.nosfy", text);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal("NOSFY003", diagnostic.Descriptor.Id);
            Assert.Equal("Rule ID 'bad1' must be upper-case letters and digits, ending in a digit (e.g. ARCH001)", diagnostic.Message);
        }

        /// <summary>Each diagnostic as "ID line:column 'spanned text' message", lines and columns from 1.</summary>
        private static string[] Describe(string text, ParseResult result) => Describe(text, result.Diagnostics);

        private static string[] Describe(string text, System.Collections.Generic.IEnumerable<NosfyDiagnostic> diagnostics) =>
            diagnostics.Select(d =>
            {
                var lineStart = d.Span.Start == 0 ? 0 : text.LastIndexOf('\n', d.Span.Start - 1) + 1;
                var line = text.Take(d.Span.Start).Count(c => c == '\n') + 1;
                return $"{d.Descriptor.Id} {line}:{d.Span.Start - lineStart + 1} '{text.Substring(d.Span.Start, d.Span.Length)}' {d.Message}";
            }).ToArray();
    }
}
