using System.Linq;
using System.Threading.Tasks;
using Nosfy.Compiler.Language;
using Nosfy.Compiler.Tests.Grammar;
using static VerifyXunit.Verifier;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// How far ahead a parser of nosfy.ebnf has to look. The generated parser
    /// (<see cref="NosfyGrammar"/>) is predictive and never backtracks, so the tokens it looks
    /// ahead must decide every choice.
    /// </summary>
    public class LookaheadTests
    {
        private static readonly GrammarChecker Checker = GrammarChecker.Load(Repository.Read("nosfy.ebnf"));

        /// <summary>The Lookahead the rules parser is generated with: the attribute's, set or not.</summary>
        private static int K
        {
            get
            {
                var attribute = typeof(NosfyGrammar).GetCustomAttributes(false).Single(a => a.GetType().Name == "GeneratedCompilerAttribute");
                return (int)attribute.GetType().GetProperty("Lookahead")!.GetValue(attribute)!;
            }
        }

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

        /// <summary>
        /// Two options that start with any number of the same expressions never part. However far
        /// the analysis may look, it stops after a bounded number of places, and the conflict
        /// names five of the sequences they share.
        /// </summary>
        [Fact]
        public void A_choice_no_lookahead_decides_stays_bounded()
        {
            var checker = GrammarChecker.Load("File ::= Item* 'a' | Item* 'b'\nItem ::= Identifier | '(' Item ')'\n");
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var conflict = Assert.Single(checker.LookaheadConflicts(64));

            Assert.True(watch.Elapsed < System.TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
            Assert.Matches(@"^File: Item\* 'a' \| Item\* 'b': both start ('\(' |ident )+'\(', .*, and \d+ more$", conflict.ToString());
        }

        [Fact]
        public void A_conflict_names_five_sequences_and_counts_the_rest() =>
            Assert.Equal(
                "C: x | y: both start 1, 2, 3, 4, 5, and 2 more",
                new MiniDsl.LookaheadConflict("C", "x", "y", System.Collections.Immutable.ImmutableArray.Create("1", "2", "3", "4", "5", "6", "7")).ToString());

        [Fact]
        public void Sees_the_end_of_the_file()
        {
            var checker = GrammarChecker.Load("File ::= 'a' 'b'?\n");

            Assert.Empty(checker.LookaheadConflicts(1));
        }
    }
}
