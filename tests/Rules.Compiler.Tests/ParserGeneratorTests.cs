using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Rules.Compiler.Tests
{
    /// <summary>The parser generator on small grammars of its own, over a token type of the test's.</summary>
    public class ParserGeneratorTests
    {
        private const string Source = """
            using Rules.ParserGenerator;

            namespace Demo
            {
                public sealed record Tok(string Kind, string Text, int Start);

                [GeneratedParser("demo.ebnf", typeof(Tok), Start = "List", Terminals = new[] { "Name", "NEWLINE" }LOOKAHEAD)]
                public static partial class DemoGrammar
                {
                    private static partial bool Matches(Tok token, string terminal) => token.Kind == terminal || "'" + token.Text + "'" == terminal;

                    private static partial bool IsEnd(Tok token) => token.Kind == "EOF";

                    private static partial bool IsError(Tok token) => false;

                    private static partial int StartOf(Tok token) => token.Start;

                    private static partial int EndOf(Tok token) => token.Start + token.Text.Length;

                    private static partial string Describe(Tok token) => token.Text;
                }
            }
            """;

        [Fact]
        public void Generates_a_parser_that_compiles()
        {
            var (compilation, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\nItem ::= 'a' Name | 'b'\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.NotNull(compilation.GetTypeByMetadataName("Demo.DemoGrammar+ItemSyntax"));
        }

        [Fact]
        public void Reports_choices_two_tokens_do_not_decide()
        {
            var (_, diagnostics) = Run("List ::= 'a' 'b' 'c' | 'a' 'b' 'd'\n");

            Assert.Equal(
                new[] { "PG003: demo.ebnf, looking 2 tokens ahead: List: 'a' 'b' 'c' | 'a' 'b' 'd': both start 'a' 'b'" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Looks_as_far_ahead_as_it_is_told()
        {
            const string grammar = "List ::= 'a' 'b' 'c' | 'a' 'b' 'd'\n";
            var (compilation, diagnostics) = Run(grammar, lookahead: 3);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains("(At(0, \"'a'\") && ((At(1, \"'b'\") && (At(2, \"'c'\")))))", string.Concat(compilation.SyntaxTrees.Select(t => t.ToString())));
        }

        [Fact]
        public void Reports_a_lookahead_below_one()
        {
            var (_, diagnostics) = Run("List ::= 'a'\n", lookahead: 0);

            Assert.Equal(new[] { "PG005: Lookahead is 0; a parser looks at least one token ahead" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_a_grammar_it_cannot_read()
        {
            var (_, diagnostics) = Run("List ::= Missing\n");

            Assert.Equal(new[] { "PG002: demo.ebnf: grammar: undefined productions: Missing" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_a_missing_grammar_file()
        {
            var (_, diagnostics) = Run(grammar: null);

            Assert.Equal(new[] { "PG001: No AdditionalFiles item is named 'demo.ebnf'" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Run(string? grammar, int? lookahead = null)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var source = Source.Replace("LOOKAHEAD", lookahead is { } k ? $", Lookahead = {k}" : "");
            var compilation = CSharpCompilation.Create(
                "Demo",
                new[] { CSharpSyntaxTree.ParseText(source, parse) },
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var texts = grammar == null ? ImmutableArray<AdditionalText>.Empty : ImmutableArray.Create<AdditionalText>(new Text("/repo/demo.ebnf", grammar));
            var driver = CSharpGeneratorDriver.Create(
                new[] { new Rules.ParserGenerator.ParserGenerator().AsSourceGenerator() },
                texts,
                parse);
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            return (output, diagnostics);
        }

        private sealed class Text : AdditionalText
        {
            private readonly string _text;

            public Text(string path, string text)
            {
                Path = path;
                _text = text;
            }

            public override string Path { get; }

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(_text);
        }
    }
}
