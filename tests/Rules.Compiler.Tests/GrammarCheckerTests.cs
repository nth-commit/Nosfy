using Rules.Compiler.Tests.Grammar;

namespace Rules.Compiler.Tests
{
    /// <summary>The samples conform to grammar/rules.ebnf as written, and the checker catches files that don't.</summary>
    public class GrammarCheckerTests
    {
        private const string Header = "namespace Contoso.Checks\n";

        private static readonly GrammarChecker Checker = GrammarChecker.Load(Repository.Read("grammar/rules.ebnf"));

        public static TheoryData<string> Samples => new TheoryData<string>
        {
            "samples/Architecture.rules",
            "samples/Style.rules",
            "samples/Minimal/Rules/Minimal.rules",
        };

        [Theory]
        [MemberData(nameof(Samples))]
        public void Every_sample_parses_unambiguously(string path)
        {
            var result = Checker.Check(Repository.Read(path));

            Assert.True(result.Outcome == CheckOutcome.Ok, $"{path}: {result}");
        }

        [Fact]
        public void Every_production_is_reachable_or_lexical() =>
            Assert.Empty(Checker.UnreachableProductions);

        [Fact]
        public void A_minimal_rule_parses()
        {
            var result = Checker.Check(Header + "rule OK1 \"Title\"\n    forbid System.Console\n");

            Assert.Equal(CheckOutcome.Ok, result.Outcome);
            Assert.Equal("ok (14 tokens)", result.Message);
        }

        [Theory]
        [InlineData("rule BAD1 \"Title\"\n    forbid System.Console ,\n", "3:27: syntax error: got punct ','")]
        [InlineData("rule BAD1 \"Title\"\n    severity error\n", "syntax error")]
        [InlineData("rule bad1 \"Title\"\n    forbid System.Console\n", "2:6: syntax error: got ident 'bad1'; expected one of: RuleId")]
        [InlineData("rule BAD1 \"Title\"\n    case\n        forbid System.Console\n", "syntax error")]
        public void Reports_syntax_errors(string rules, string expected)
        {
            var result = Checker.Check(Header + rules);

            Assert.Equal(CheckOutcome.SyntaxError, result.Outcome);
            Assert.Contains(expected, result.Message);
        }

        [Fact]
        public void Reports_a_missing_header()
        {
            var result = Checker.Check("rule BAD1 \"Title\"\n    forbid System.Console\n");

            Assert.Equal(CheckOutcome.SyntaxError, result.Outcome);
            Assert.StartsWith("1:1: syntax error: got kw 'rule'; expected one of: ", result.Message);
            Assert.Contains("'namespace'", result.Message);
        }

        [Theory]
        [InlineData("rule BAD1 \"Title\" {\n    forbid System.Console\n}\n", "2:19: lexical error: unexpected character '{'")]
        [InlineData("rule BAD1 \"Title\n    forbid System.Console\n", "2:11: lexical error: unterminated string")]
        [InlineData("rule BAD1 \"Ti\\qtle\"\n    forbid System.Console\n", "2:14: lexical error: invalid escape in string")]
        [InlineData("rule BAD1 \"Title\"\n    forbid System.Console\n    example ```\n        class C { }\n", "4:13: lexical error: unterminated code block")]
        [InlineData("rule BAD1 \"Title\"\n    forbid System.Console\n    example ```", "4:13: lexical error: unterminated code block")]
        [InlineData("rule BAD1 \"Title\"\n    forbid System.Console\n    example ```python\n        x\n        ```\n", "4:13: lexical error: unexpected code block info string 'python'")]
        [InlineData("rule BAD1 \"Title\"\n    forbid System.Console /* open\n", "3:27: lexical error: unterminated comment")]
        [InlineData("rule BAD1 \"Title\"\n\tforbid System.Console\n", "3:2: lexical error: indent with spaces, not tabs")]
        [InlineData("rule BAD1 \"Title\"\n        forbid System.Console\n    severity error\n", "4:5: lexical error: indentation matches no enclosing line")]
        [InlineData("rule BAD1 \"Title\"\n    forbid @ System.Console\n", "3:12: lexical error: invalid identifier")]
        public void Reports_lexical_errors(string rules, string expected)
        {
            var result = Checker.Check(Header + rules);

            Assert.Equal(CheckOutcome.LexicalError, result.Outcome);
            Assert.Equal(expected, result.Message);
        }

        [Fact]
        public void Reports_an_indented_first_line()
        {
            var result = Checker.Check("  namespace Contoso.Checks\n");

            Assert.Equal("1:3: lexical error: the first line must not be indented", result.Message);
        }

        [Fact]
        public void Reports_ambiguity_with_the_production_that_has_two_derivations()
        {
            var checker = GrammarChecker.Load("File ::= A | B\nA ::= 'x'\nB ::= 'x'\n");

            var result = checker.Check("x\n");

            Assert.Equal(CheckOutcome.Ambiguous, result.Outcome);
            Assert.Equal("parses, but ambiguously (2 derivations)", result.Message);
            Assert.Equal(new[] { "1:1-1:1: File: x" }, result.Ambiguities);
        }

        [Theory]
        [InlineData("File ::= Missing\n", "grammar: undefined productions: Missing")]
        [InlineData("File ::= 'x'\nFile ::= 'y'\n", "grammar: File defined twice")]
        [InlineData("File ::= ( 'x'\n", "grammar: unbalanced parentheses in File")]
        [InlineData("File ::= 'x' /* open\n", "grammar: unterminated comment")]
        public void Rejects_a_malformed_grammar(string grammar, string message)
        {
            var error = Assert.Throws<GrammarException>(() => GrammarChecker.Load(grammar));

            Assert.Equal(message, error.Message);
        }
    }
}
