using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;

namespace Nosfy.Compiler.Tests
{
    /// <summary>The messages the example runner gives when an example in a rules file fails.</summary>
    public class ExampleRunnerTests
    {
        private const string Path = "Minimal.nosfy";

        private static readonly string Minimal = Repository.Read("samples/Minimal/Rules/Minimal.nosfy");

        [Theory]
        [InlineData(
            "public System.DateTime Read() => System.DateTime.[|Now|];",
            "public System.DateTime Read() => [|System|].DateTime.Now;",
            "Minimal.nosfy(31,48): error NOSFY010: MIN001 example: expected MIN001 at 'System' (3,38), but it was reported at 'Now' (3,54)")]
        [InlineData(
            "public System.DateTime Read() => System.DateTime.[|Now|];",
            "public System.DateTime Read() => [|default|];",
            "Minimal.nosfy(31,48): error NOSFY010: MIN001 example: expected MIN001 at 'default' (3,38), but it wasn't reported")]
        [InlineData(
            "public System.DateTimeOffset Read(System.TimeProvider time) => time.GetUtcNow();",
            "public System.DateTimeOffset Read(System.TimeProvider time) => [|time|].GetUtcNow();",
            "Minimal.nosfy(35,5): error NOSFY010: MIN001 nonexample \"TimeProvider is the replacement\": a nonexample can't mark spans with [| |]")]
        [InlineData(
            "public System.DateTimeOffset Read(System.TimeProvider time) => time.GetUtcNow();",
            "public System.DateTimeOffset Read(System.TimeProvider time) => tme.GetUtcNow();",
            "Minimal.nosfy(38,76): error CS0103: MIN001 nonexample \"TimeProvider is the replacement\": The name 'tme' does not exist in the current context")]
        public async Task A_failing_example_names_the_rule_the_example_and_the_reason(string original, string replacement, string expected)
        {
            var text = Minimal.Replace(original, replacement);
            Assert.NotEqual(Minimal, text);

            var result = await Run(text);

            Assert.Equal(expected, Assert.Single(result.Failures).ToString());
        }

        [Fact]
        public async Task An_unmarked_example_fails_when_nothing_is_reported()
        {
            var text = Minimal.Replace(
                "public System.DateTime Read() => System.DateTime.[|Now|];",
                "public System.DateTime Read() => default;")
                .Replace("    example ```\n        public class Clock", "    example \"unmarked\" ```\n        public class Clock");

            var result = await Run(text);

            Assert.Equal(new[] { "Minimal.nosfy(28,5): error NOSFY010: MIN001 example \"unmarked\": expected MIN001, but it wasn't reported" }, result.Failures.Select(f => f.ToString()));
        }

        [Fact]
        public async Task A_file_with_syntax_errors_runs_no_examples()
        {
            var result = await Run(Minimal.Replace("forbid reference System.Console", "forbid reference System.Console ,"));

            Assert.Empty(result.Failures);
            Assert.Equal(0, result.Passed);
        }

        /// <summary>An editor's check compiles the examples as a run does, with no analyzer to check them against.</summary>
        [Fact]
        public async Task Compiling_without_an_analyzer_finds_the_examples_compile_errors()
        {
            var text = Minimal.Replace(
                "public System.DateTimeOffset Read(System.TimeProvider time) => time.GetUtcNow();",
                "public System.DateTimeOffset Read(System.TimeProvider time) => tme.GetUtcNow();");

            var found = await new ExampleRunner.ExampleRunner(ImmutableArray<Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer>.Empty).CompileFileAsync(Path, text);

            Assert.Equal(
                "Minimal.nosfy(38,76): error CS0103: MIN001 nonexample \"TimeProvider is the replacement\": The name 'tme' does not exist in the current context",
                Assert.Single(found).ToString());
        }

        [Fact]
        public async Task Compiling_without_an_analyzer_checks_no_example()
        {
            // A full run fails this example: MIN001 is reported at 'Now'.
            var text = Minimal.Replace(
                "public System.DateTime Read() => System.DateTime.[|Now|];",
                "public System.DateTime Read() => [|System|].DateTime.Now;");

            var found = await new ExampleRunner.ExampleRunner(ImmutableArray<Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer>.Empty).CompileFileAsync(Path, text);

            Assert.Empty(found);
        }

        private static Task<ExampleRunner.FileResult> Run(string text)
        {
            var analyzer = GeneratorTests.BuildAnalyzer("samples/Minimal/Rules/Minimal.nosfy");
            var runner = new ExampleRunner.ExampleRunner(ImmutableArray.Create(analyzer));
            return runner.RunFileAsync(Path, text);
        }
    }
}
