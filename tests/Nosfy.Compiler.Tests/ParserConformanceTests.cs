using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Nosfy.Compiler.Language;
using Nosfy.Compiler.Tests.Grammar;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// The compiler's parser and lexer against nosfy.ebnf, as the
    /// <see cref="GrammarChecker"/> interprets it. A failure means the two have drifted
    /// apart: change the grammar, the parser, or both.
    /// </summary>
    public class ParserConformanceTests
    {
        private static readonly GrammarChecker Checker = GrammarChecker.Load(Repository.Read("nosfy.ebnf"));

        /// <summary>
        /// Words the language dropped. The grammar reads them as names; the compiler reports
        /// them and reads on, so its error on one doesn't count.
        /// </summary>
        private static readonly string[] DroppedWords = { "at" };

        /// <summary>Every .nosfy file in the repository: the samples and every test case.</summary>
        public static TheoryData<string> Files()
        {
            var data = new TheoryData<string>();
            foreach (var folder in new[] { "samples", "tests" })
            {
                var root = Repository.Path(folder);
                foreach (var file in Directory.GetFiles(root, "*.nosfy", SearchOption.AllDirectories)
                    .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                    .OrderBy(f => f, StringComparer.Ordinal))
                {
                    data.Add(Path.GetRelativePath(Repository.Root, file).Replace('\\', '/'));
                }
            }

            return data;
        }

        /// <summary>
        /// The parser reports a syntax or lexical error exactly when the file doesn't conform
        /// to the grammar, and every file that conforms does so in one way only. For a file
        /// that doesn't, the parser reports an error on the line where the grammar fails.
        /// The parser recovers and may report more; the checker stops at its first error,
        /// and lexes the whole file before it parses.
        /// </summary>
        [Theory]
        [MemberData(nameof(Files))]
        public void Parser_accepts_exactly_what_the_grammar_accepts(string path)
        {
            var text = Repository.Read(path);
            var grammar = Checker.Check(text);
            var parser = Parser.Parse(text);
            var parserErrors = parser.Diagnostics.Where(d => d.IsError && !DroppedWords.Contains(text.Substring(d.Span.Start, d.Span.Length))).ToList();

            Assert.True(grammar.Outcome != CheckOutcome.Ambiguous, $"{path}: {grammar}");

            var grammarAccepts = grammar.Outcome == CheckOutcome.Ok;
            var parserAccepts = parserErrors.Count == 0;
            var parserLines = parserErrors.Select(d => Position(text, d.Span.Start).Line).ToList();
            var grammarLine = ErrorLine.Match(grammar.Message) is { Success: true } m ? int.Parse(m.Groups[1].Value) : (int?)null;
            // The checker reports an unexpected INDENT at the end of the line before it, and the parser
            // may report it on the indented line, after any blank lines.
            var lines = text.Split('\n');
            bool SameError(int line) => line == grammarLine
                || (grammar.Message.Contains("got indent") && line > grammarLine && Enumerable.Range(grammarLine.Value, line - grammarLine.Value - 1).All(l => lines[l].Trim().Length == 0 || lines[l].TrimStart().StartsWith("//")));
            Assert.True(
                grammarAccepts == parserAccepts && (grammarAccepts || parserLines.Any(SameError)),
                $"{path}: the grammar {(grammarAccepts ? "accepts" : "rejects")} it, the parser {(parserAccepts ? "accepts" : "rejects")} it" +
                $"{(grammarAccepts || parserAccepts ? "" : ", but on different lines")}.\n" +
                $"  grammar: {grammar.Message}\n" +
                $"  parser:  {string.Join("\n           ", parserErrors.Select(d => $"{Position(text, d.Span.Start).Line}:{Position(text, d.Span.Start).Column}: {d.Message}"))}");
        }

        /// <summary>The compiler reserves exactly the words the grammar quotes.</summary>
        [Fact]
        public void Keywords_are_the_words_the_grammar_quotes()
        {
            Assert.Equal(
                Checker.Keywords.OrderBy(k => k, StringComparer.Ordinal),
                NosfyLexer.Keywords.OrderBy(k => k, StringComparer.Ordinal));
        }

        /// <summary>The compiler's lexer reads exactly the punctuation the grammar quotes.</summary>
        [Fact]
        public void Punctuation_is_what_the_grammar_quotes()
        {
            Assert.Equal(
                Checker.Punctuation.OrderBy(p => p, StringComparer.Ordinal),
                NosfyLexer.Punctuation.OrderBy(p => p, StringComparer.Ordinal));
        }

        /// <summary>The "line:column:" a checker error starts with.</summary>
        private static readonly Regex ErrorLine = new Regex(@"^(\d+):\d+: ");

        private static (int Line, int Column) Position(string text, int offset)
        {
            var line = 1;
            var lineStart = 0;
            for (var i = 0; i < offset && i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    line++;
                    lineStart = i + 1;
                }
            }

            return (line, offset - lineStart + 1);
        }
    }
}
