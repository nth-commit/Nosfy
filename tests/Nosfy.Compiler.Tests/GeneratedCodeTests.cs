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

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// The code MiniDsl writes for Nosfy, kept in GeneratedCode/ as one snapshot per
    /// generated file: X#Y.Parser.g.verified.cs. A change to the generator shows up there
    /// as a diff. Run with UPDATE_SNAPSHOTS=1 to accept the new code.
    /// </summary>
    public class GeneratedCodeTests
    {
        /// <summary>
        /// The lexer's tokens, the parser and the compiler Nosfy.Compiler builds from nosfy.ebnf.
        /// Nosfy.Compiler has the union types in its Polyfills.cs, so the generator adds none.
        /// </summary>
        [Fact]
        public Task Nosfy_parser() =>
            VerifyGenerated(
                Repository.Read("src/Nosfy.Compiler/Language/NosfyGrammar.cs"),
                "nosfy.ebnf",
                Repository.Read("nosfy.ebnf"),
                compiles: false,
                Repository.Read("src/Nosfy.Compiler/Language/NosfyLexer.cs"),
                Repository.Read("src/Nosfy.Compiler/Language/NosfyCompiler.cs"),
                Repository.Read("src/Nosfy.Compiler/Polyfills.cs"));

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
                new[] { new MiniDsl.ParserGenerator().AsSourceGenerator() },
                ImmutableArray.Create<AdditionalText>(new Text("/repo/" + grammarName, grammar)),
                parse);
            var run = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
            var result = run.GetRunResult().Results.Single();

            Assert.Empty(result.Diagnostics.Select(d => d.ToString()));
            if (compiles)
            {
                Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            }

            // The attributes' source, and Roslyn's [Embedded] that marks them, are the same for every grammar.
            var targets = result.GeneratedSources
                .Where(s => s.HintName is not ("MiniDslAttributes.g.cs" or "Microsoft.CodeAnalysis.EmbeddedAttribute.cs"))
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
