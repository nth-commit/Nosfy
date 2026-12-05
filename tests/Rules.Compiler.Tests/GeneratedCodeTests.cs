using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using VerifyTests;
using static VerifyXunit.Verifier;

namespace Rules.Compiler.Tests
{
    /// <summary>
    /// The code the parser generator writes, kept in GeneratedCode/ as one snapshot per
    /// generated file: X#Y.Parser.g.verified.cs. A change to the generator shows up there
    /// as a diff. Run with UPDATE_SNAPSHOTS=1 to accept the new code.
    /// </summary>
    public class GeneratedCodeTests
    {
        private const string Calc = """
            File   ::= Line ( NEWLINE Line )*
            Line   ::= Let | Print
            Let    ::= 'let' Name '=' Number
            Print  ::= 'print' Name
            """;

        private const string CalcClass = """
            using Rules.ParserGenerator;

            namespace Demo
            {
                [GeneratedParser("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
                internal static partial class Calc
                {
                    private static partial string? ExpectedLabel(Expectation at) => at switch
                    {
                        Kind.Line => "a statement",
                        _ => null,
                    };

                    private static partial string? FoundLabel(Token token) => null;
                }
            }
            """;

        /// <summary>The class with the token types alone.</summary>
        private const string CalcTokensClass = """
            using Rules.ParserGenerator;

            namespace Demo
            {
                [GeneratedLexer("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
                internal static partial class Calc
                {
                }
            }
            """;

        /// <summary>The token types alone, for a class that has its own lexer and parser.</summary>
        [Fact]
        public Task Calc_lexer() =>
            VerifyGenerated(CalcTokensClass, "calc.ebnf", Calc, compiles: true);

        /// <summary>
        /// A small grammar, with a choice of productions, recovery by lines, a union for Line,
        /// and the types the compiler needs for unions.
        /// </summary>
        [Fact]
        public Task Calc_parser() =>
            VerifyGenerated(CalcClass, "calc.ebnf", Calc, compiles: true);

        /// <summary>
        /// The parser Rules.Compiler builds from grammar/rules.ebnf. Rules.Compiler has the union
        /// types in its Polyfills.cs, so the generator adds none.
        /// </summary>
        [Fact]
        public Task Rules_parser() =>
            VerifyGenerated(
                Repository.Read("src/Rules.Compiler/Language/RulesGrammar.cs"),
                "rules.ebnf",
                Repository.Read("grammar/rules.ebnf"),
                compiles: false,
                Repository.Read("src/Rules.Compiler/Polyfills.cs"));

        /// <param name="compiles">Whether the source and the generated code compile on their own, which the test checks.</param>
        private static Task VerifyGenerated(string source, string grammarName, string grammar, bool compiles, params string[] more)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var compilation = CSharpCompilation.Create(
                "Generated",
                new[] { source }.Concat(more).Select(s => CSharpSyntaxTree.ParseText(s, parse)),
                TestReferences.Platform.Add(MetadataReference.CreateFromFile(typeof(TextSpan).Assembly.Location)),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var driver = CSharpGeneratorDriver.Create(
                new[] { new Rules.ParserGenerator.ParserGenerator().AsSourceGenerator() },
                ImmutableArray.Create<AdditionalText>(new Text("/repo/" + grammarName, grammar)),
                parse);
            var run = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
            var result = run.GetRunResult().Results.Single();

            Assert.Empty(result.Diagnostics.Select(d => d.ToString()));
            if (compiles)
            {
                Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            }

            // The attributes' source is the same for every grammar.
            var targets = result.GeneratedSources
                .Where(s => s.HintName != "GeneratedAttributes.g.cs")
                .OrderBy(s => s.HintName, System.StringComparer.Ordinal)
                .Select(s => new Target("cs", s.SourceText.ToString(), Path.GetFileNameWithoutExtension(s.HintName)));
            return Verify(targets).UseDirectory("GeneratedCode");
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
