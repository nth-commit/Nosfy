using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Rules.Compiler.Language;

namespace Rules.Compiler.Tests
{
    /// <summary>
    /// Every code block in the samples compiles against its file's preludes. The example
    /// runner checks only rules the compiler supports; this catches broken examples in
    /// the rest before those rules are supported.
    /// </summary>
    public class SampleExampleTests
    {
        private static readonly ImmutableArray<MetadataReference> PlatformReferences = ExampleRunner.ExampleRunner.PlatformReferences();

        public static TheoryData<string> Samples => new TheoryData<string>
        {
            "samples/architecture.rules",
            "samples/style.rules",
            "samples/Minimal/Rules/minimal.rules",
        };

        [Theory]
        [MemberData(nameof(Samples))]
        public void Every_example_compiles_against_the_prelude(string path)
        {
            var text = Repository.Read(path);
            var parse = Parser.Parse(text);
            Assert.Empty(parse.Diagnostics.Select(d => d.Message));

            var preludes = parse.RuleSet.Items.Select(i => i.Value).OfType<PreludeSyntax>().ToList();
            var shared = preludes.Where(p => p.AssemblyName == null).Select(p => p.Code.Value).ToList();
            var references = PlatformReferences.AddRange(preludes
                .Where(p => p.AssemblyName != null)
                .Select(p => Compile(p.AssemblyName!.Value, new[] { p.Code.Value }, PlatformReferences, out _).ToMetadataReference()));

            var problems = new List<string>();
            var count = 0;
            foreach (var (where, code) in CodeBlocks(parse.RuleSet, text))
            {
                count++;
                Compile("Example", shared.Append(code), references, out var errors);
                if (errors.Count > 0)
                {
                    problems.Add($"{where}: {string.Join("; ", errors.Take(3))}");
                }
            }

            Assert.True(count > 0);
            Assert.True(problems.Count == 0, $"{problems.Count} of {count} code blocks in {path} don't compile:\n" + string.Join("\n", problems));
        }

        private static IEnumerable<(string Where, string Code)> CodeBlocks(RuleSetSyntax ruleSet, string text)
        {
            var examples = ruleSet.Filters.SelectMany(f => f.Examples.Select(e => (Owner: $"filter {f.Name.Value}", Example: e)))
                .Concat(ruleSet.Rules.SelectMany(r => r.Bodies.SelectMany(b => b.Examples).Select(e => (Owner: $"rule {r.Id.Value}", Example: e))));
            foreach (var (owner, example) in examples)
            {
                var line = text.Take(example.Span.Start).Count(c => c == '\n') + 1;
                var where = $"{owner}, line {line}";
                switch (example)
                {
                    case ViolationExampleSyntax violation:
                        yield return (where, Unmark(violation.Code.Value));
                        break;
                    case CounterexampleSyntax counter:
                        yield return (where, Unmark(counter.Code.Value));
                        break;
                    case FixExampleSyntax fix:
                        yield return (where, Unmark(fix.Before.Value));

                        // A fix that leaves a $todo produces code that compiles only once a person finishes it.
                        if (!fix.After.Value.Contains("/* TODO("))
                        {
                            yield return (where + " (becomes)", fix.After.Value);
                        }

                        break;
                }
            }
        }

        private static string Unmark(string code) => ExampleRunner.Markup.Parse(code).Code;

        private static CSharpCompilation Compile(string name, IEnumerable<string> sources, ImmutableArray<MetadataReference> references, out List<string> errors)
        {
            var compilation = CSharpCompilation.Create(
                name,
                sources.Select(s => CSharpSyntaxTree.ParseText(s, new CSharpParseOptions(LanguageVersion.Preview))),
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            errors = compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Id} {d.GetMessage()} in '{d.Location.SourceTree?.GetText().GetSubText(d.Location.SourceSpan)}'")
                .ToList();
            return compilation;
        }
    }
}
