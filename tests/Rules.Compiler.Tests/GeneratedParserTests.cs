using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Text;
using Rules.Compiler.Language;
using Rules.Compiler.Tests.Grammar;
using static VerifyXunit.Verifier;

namespace Rules.Compiler.Tests
{
    /// <summary>
    /// The parser generated from grammar/rules.ebnf (<see cref="RulesGrammar"/>) beside the
    /// hand-written <see cref="Parser"/>, on every .rules file in the repository. The generated
    /// parser is to replace the hand-written one once the two report the same errors.
    /// </summary>
    public class GeneratedParserTests
    {
        public static TheoryData<string> Files() => ParserConformanceTests.Files();

        /// <summary>Both parsers accept the file, or both report an error on the same first line.</summary>
        [Theory]
        [MemberData(nameof(Files))]
        public void Rejects_what_the_hand_written_parser_rejects(string path)
        {
            var text = Repository.Read(path);
            var hand = HandWritten(text);
            var generated = Generated(text).Diagnostics;

            Assert.True(
                hand.Count == 0 == (generated.Count == 0) && (hand.Count == 0 || hand[0].Line == generated[0].Line),
                $"{path}:\n  hand-written: {string.Join("\n                ", hand)}\n  generated:    {string.Join("\n                ", generated)}");
        }

        /// <summary>The tree holds every token of the file, in order, and spans what it holds.</summary>
        [Theory]
        [MemberData(nameof(Files))]
        public void The_tree_holds_every_token(string path)
        {
            var text = Repository.Read(path);
            var tokens = Lexer.Lex(text, new List<RulesDiagnostic>());
            var result = RulesGrammar.Parse(tokens);

            Assert.Equal(tokens.Take(tokens.Length - 1), Leaves(result.Root).Select(l => l.Token));
            AssertSpans(result.Root);
        }

        /// <summary>The errors of both parsers, for each file either rejects.</summary>
        [Fact]
        public Task Errors_side_by_side()
        {
            var report = new StringBuilder();
            foreach (var path in Files())
            {
                var text = Repository.Read(path);
                var hand = HandWritten(text);
                var generated = Generated(text).Diagnostics;
                if (hand.Count == 0 && generated.Count == 0)
                {
                    continue;
                }

                report.Append(path).Append('\n');
                foreach (var error in hand)
                {
                    report.Append("  hand       ").Append(error).Append('\n');
                }

                foreach (var error in generated)
                {
                    report.Append("  generated  ").Append(error).Append('\n');
                }
            }

            return Verify(report.ToString());
        }

        [Fact]
        public void Typed_views_read_the_tree()
        {
            var result = RulesGrammar.Parse(Lexer.Lex(Repository.Read("samples/Minimal/Rules/Minimal.rules"), new List<RulesDiagnostic>()));
            var file = RulesGrammar.FileSyntax.From(result.Root)!.Value;

            Assert.Empty(result.Diagnostics);
            Assert.Equal("Contoso", string.Join(".", file.Header!.Value.QualifiedName!.Value.Identifiers.Select(i => i.Token.Value)));

            var rules = file.FileBody!.Value.Items.Select(i => i.Rule).Where(r => r != null).Select(r => r!.Value).ToList();
            Assert.Equal(new[] { "MIN001", "MIN002", "MIN003", "MIN004" }, rules.Select(r => r.RuleId!.Token.Value));
            Assert.Equal(new[] { "warning", "error", "warning", "warning" }, rules.Select(r => r.Settings.First().Severity!.Value.Node.Children.OfType<RulesGrammar.Leaf>().First().Token.Value));
            Assert.Equal("EntryPoint", file.FileBody!.Value.Items.Select(i => i.Selector).Single(s => s != null)!.Value.Identifier!.Token.Value);
        }

        private sealed record Error(int Line, int Column, string Message)
        {
            public override string ToString() => $"{Line}:{Column}: {Message}";
        }

        private static List<Error> HandWritten(string text) =>
            Parser.Parse(text).Diagnostics.Where(d => d.IsError).Select(d => At(text, d.Span.Start, d.Message)).ToList();

        /// <summary>The lexer's errors and the generated parser's, with the hand-written parser's rule: a line the lexer couldn't read gets no syntax errors.</summary>
        private static (List<Error> Diagnostics, RulesGrammar.Node Root) Generated(string text)
        {
            var lexical = new List<RulesDiagnostic>();
            var tokens = Lexer.Lex(text, lexical);
            var result = RulesGrammar.Parse(tokens);
            var badLines = lexical.Select(d => At(text, d.Span.Start, "").Line).ToHashSet();
            var errors = lexical.Select(d => (d.Span.Start, Error: At(text, d.Span.Start, d.Message)))
                .Concat(result.Diagnostics.Select(d => (d.Start, Error: At(text, d.Start, d.Message))).Where(d => !badLines.Contains(d.Error.Line)))
                .OrderBy(d => d.Start)
                .Select(d => d.Error)
                .ToList();
            return (errors, result.Root);
        }

        private static Error At(string text, int offset, string message)
        {
            var position = SourceText.From(text).Lines.GetLinePosition(offset);
            return new Error(position.Line + 1, position.Character + 1, message);
        }

        private static IEnumerable<RulesGrammar.Leaf> Leaves(RulesGrammar.Element element) => element switch
        {
            RulesGrammar.Leaf leaf => new[] { leaf },
            RulesGrammar.Node node => node.Children.SelectMany(Leaves),
            _ => Enumerable.Empty<RulesGrammar.Leaf>(),
        };

        private static void AssertSpans(RulesGrammar.Node node)
        {
            foreach (var child in node.Children)
            {
                if (child is RulesGrammar.Node inner)
                {
                    Assert.True(node.Start <= inner.Start && inner.End <= node.End, $"{inner} is outside {node}");
                    AssertSpans(inner);
                }
            }
        }
    }
}
