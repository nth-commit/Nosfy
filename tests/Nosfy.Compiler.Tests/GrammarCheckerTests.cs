using Nosfy.Compiler.Tests.Grammar;
using MiniDsl;

namespace Nosfy.Compiler.Tests
{
    /// <summary>The samples conform to nosfy.ebnf as written, and the checker catches files that don't.</summary>
    public class GrammarCheckerTests
    {
        private static readonly GrammarChecker Checker = GrammarChecker.Load(Repository.Read("nosfy.ebnf"));

        public static TheoryData<string> Samples => new TheoryData<string>
        {
            "samples/Architecture.nosfy",
            "samples/Style.nosfy",
            "samples/EfCore.nosfy",
            "samples/Json.nosfy",
            "samples/Minimal/Rules/Minimal.nosfy",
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
            var result = Checker.Check("rule OK1 \"Title\"\n    forbid reference System.Console\n");

            Assert.Equal(CheckOutcome.Ok, result.Outcome);
            Assert.Equal("ok (10 tokens)", result.Message);
        }

        [Theory]
        [InlineData("rule BAD1 \"Title\"\n    forbid reference System.Console ,\n", "2:37: syntax error: got punct ','")]
        [InlineData("rule BAD1 \"Title\"\n    severity error\n", "syntax error")]
        [InlineData("rule BAD1 \"Title\"\n    case\n        forbid reference System.Console\n", "syntax error")]
        public void Reports_syntax_errors(string rules, string expected)
        {
            var result = Checker.Check(rules);

            Assert.Equal(CheckOutcome.SyntaxError, result.Outcome);
            Assert.Contains(expected, result.Message);
        }

        [Theory]
        [InlineData("rule OK1 \"Title\"\n    forbid reference System.Console\n")]
        [InlineData("version 1\nrule OK1 \"Title\"\n    forbid reference System.Console\n")]
        [InlineData("alias Out = System.Console\nrule OK1 \"Title\"\n    forbid reference Out.Write\n")]
        public void A_file_needs_no_namespace_line(string rules) =>
            Assert.Equal(CheckOutcome.Ok, Checker.Check(rules).Outcome);

        [Theory]
        [InlineData("rule BAD1 \"Title\" {\n    forbid reference System.Console\n}\n", "1:19: lexical error: unexpected character '{'")]
        [InlineData("rule BAD1 \"Title\n    forbid reference System.Console\n", "1:11: lexical error: unterminated string")]
        [InlineData("rule BAD1 \"Ti\\qtle\"\n    forbid reference System.Console\n", "1:14: lexical error: invalid escape in string")]
        [InlineData("rule BAD1 \"Title\"\n    forbid reference System.Console\n    example ```\n        class C { }\n", "3:13: lexical error: unterminated code block")]
        [InlineData("rule BAD1 \"Title\"\n    forbid reference System.Console\n    example ```", "3:13: lexical error: unterminated code block")]
        [InlineData("rule BAD1 \"Title\"\n    forbid reference System.Console\n    example ```python\n        x\n        ```\n", "3:13: lexical error: unexpected code block info string 'python'")]
        [InlineData("rule BAD1 \"Title\"\n    forbid reference System.Console /* open\n", "2:37: lexical error: unterminated comment")]
        [InlineData("rule BAD1 \"Title\"\n\tforbid reference System.Console\n", "2:2: lexical error: indent with spaces, not tabs")]
        [InlineData("rule BAD1 \"Title\"\n        forbid reference System.Console\n    severity error\n", "3:5: lexical error: indentation matches no enclosing line")]
        [InlineData("rule BAD1 \"Title\"\n    forbid reference @ System.Console\n", "2:22: lexical error: invalid identifier")]
        public void Reports_lexical_errors(string rules, string expected)
        {
            var result = Checker.Check(rules);

            Assert.Equal(CheckOutcome.LexicalError, result.Outcome);
            Assert.Equal(expected, result.Message);
        }

        [Fact]
        public void Reports_an_indented_first_line()
        {
            var result = Checker.Check("  rule OK1 \"Title\"\n    forbid reference System.Console\n");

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
