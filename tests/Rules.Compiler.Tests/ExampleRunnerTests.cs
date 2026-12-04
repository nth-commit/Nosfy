using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;

namespace Rules.Compiler.Tests
{
    /// <summary>The messages the example runner gives when an example in a rules file fails.</summary>
    public class ExampleRunnerTests
    {
        private const string Path = "minimal.rules";

        private static readonly string Minimal = Repository.Read("samples/Minimal/Rules/minimal.rules");

        [Theory]
        [InlineData(
            "public System.DateTime Read() => System.DateTime.[|Now|];",
            "public System.DateTime Read() => [|System|].DateTime.Now;",
            "minimal.rules(22,5): error RULES010: MIN001 example: expected MIN001 at 'System' (3,38), but it was reported at 'Now' (3,54)")]
        [InlineData(
            "public System.DateTime Read() => System.DateTime.[|Now|];",
            "public System.DateTime Read() => [|default|];",
            "minimal.rules(22,5): error RULES010: MIN001 example: expected MIN001 at 'default' (3,38), but it was reported at no span")]
        [InlineData(
            "public System.DateTimeOffset Read(System.TimeProvider time) => time.GetUtcNow();",
            "public System.DateTimeOffset Read(System.TimeProvider time) => [|time|].GetUtcNow();",
            "minimal.rules(29,5): error RULES010: MIN001 counterexample \"TimeProvider is the replacement\": a counterexample can't mark spans with [| |]")]
        [InlineData(
            "public System.DateTimeOffset Read(System.TimeProvider time) => time.GetUtcNow();",
            "public System.DateTimeOffset Read(System.TimeProvider time) => tme.GetUtcNow();",
            "minimal.rules(32,76): error CS0103: MIN001 counterexample \"TimeProvider is the replacement\": The name 'tme' does not exist in the current context")]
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

            Assert.Equal(new[] { "minimal.rules(22,5): error RULES010: MIN001 example \"unmarked\": expected MIN001, but it wasn't reported" }, result.Failures.Select(f => f.ToString()));
        }

        [Fact]
        public async Task A_file_with_syntax_errors_runs_no_examples()
        {
            var result = await Run(Minimal.Replace("forbid System.Console", "forbid System.Console ,"));

            Assert.Empty(result.Failures);
            Assert.Equal(0, result.Passed);
        }

        private static Task<ExampleRunner.FileResult> Run(string text)
        {
            var analyzer = GeneratorTests.BuildAnalyzer("samples/Minimal/Rules/minimal.rules");
            var runner = new ExampleRunner.ExampleRunner(ImmutableArray.Create(analyzer));
            return runner.RunFileAsync(Path, text);
        }
    }
}
