using System.Linq;
using System.Threading.Tasks;
using Rules.Compiler.Language;
using Rules.Compiler.Tests.Grammar;
using static VerifyXunit.Verifier;

namespace Rules.Compiler.Tests
{
    /// <summary>
    /// How far ahead a parser of grammar/rules.ebnf has to look. The generated parser
    /// (<see cref="RulesGrammar"/>) is predictive and never backtracks, so the tokens it looks
    /// ahead must decide every choice.
    /// </summary>
    public class LookaheadTests
    {
        private static readonly GrammarChecker Checker = GrammarChecker.Load(Repository.Read("grammar/rules.ebnf"));

        /// <summary>The Lookahead the rules parser is generated with.</summary>
        private static int K => (int)typeof(RulesGrammar).GetCustomAttributesData()
            .Single(a => a.AttributeType.Name == "GeneratedParserAttribute")
            .NamedArguments.Single(a => a.MemberName == "Lookahead").TypedValue.Value!;

        [Fact]
        public void The_parser_s_lookahead_decides_every_choice() =>
            Assert.Empty(Checker.LookaheadConflicts(K).Select(c => c.ToString()));

        /// <summary>
        /// The choices one token doesn't decide. A new line here is a new place where the
        /// parser has to look at a second token; keep the list short.
        /// </summary>
        [Fact]
        public Task Choices_that_need_a_second_token() =>
            Verify(string.Join("\n", Checker.LookaheadConflicts(1)));

        [Fact]
        public void Finds_alternatives_that_start_alike()
        {
            var checker = GrammarChecker.Load("File ::= 'a' 'b' | 'a' 'c'\n");

            Assert.Equal(new[] { "File: 'a' 'b' | 'a' 'c': both start 'a'" }, checker.LookaheadConflicts(1).Select(c => c.ToString()));
            Assert.Empty(checker.LookaheadConflicts(2));
        }

        [Fact]
        public void Finds_an_optional_part_that_starts_like_what_follows_it()
        {
            var checker = GrammarChecker.Load("File ::= A 'x'\nA ::= 'x'?\n");

            Assert.Equal(new[] { "A, at 'x'?: 'x' | what follows: both start 'x'" }, checker.LookaheadConflicts(1).Select(c => c.ToString()));
        }

        /// <summary>A and B can be empty, so the 'x' or 'y' after them counts. Only 'a' 'a' is shared.</summary>
        [Fact]
        public void Looks_through_productions_that_can_be_empty()
        {
            var checker = GrammarChecker.Load("File ::= A 'x' | B 'y'\nA ::= 'a'*\nB ::= 'a'*\n");

            Assert.Equal(
                new[] { "File: A 'x' | B 'y': both start 'a' 'a'" },
                checker.LookaheadConflicts(2).Select(c => c.ToString()));
        }

        [Fact]
        public void Nested_choices_are_named_after_their_production()
        {
            var checker = GrammarChecker.Load("File ::= 'a' ( 'b' 'c' | 'b' 'd' ) ( NEWLINE 'e' )*\n");

            Assert.Equal(
                new[] { "File, in 'b' 'c' | 'b' 'd': 'b' 'c' | 'b' 'd': both start 'b'" },
                checker.LookaheadConflicts(1).Select(c => c.ToString()));
        }

        [Fact]
        public void Sees_the_end_of_the_file()
        {
            var checker = GrammarChecker.Load("File ::= 'a' 'b'?\n");

            Assert.Empty(checker.LookaheadConflicts(1));
        }
    }
}
