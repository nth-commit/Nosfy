using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Rules.Compiler.Binding;
using Rules.Compiler.Language;
using Rules.ExampleRunner;

namespace Rules.Compiler.Tests
{
    /// <summary>
    /// Every code block in the samples compiles against its file's preludes. The example
    /// runner checks only rules the compiler supports; this catches broken examples in
    /// the rest before those rules are supported.
    /// </summary>
    public class SampleExampleTests
    {
        public static TheoryData<string> Samples => new TheoryData<string>
        {
            "samples/Architecture.rules",
            "samples/Style.rules",
            "samples/Minimal/Rules/Minimal.rules",
        };

        [Theory]
        [MemberData(nameof(Samples))]
        public void Every_example_compiles_against_the_prelude(string path)
        {
            var text = Repository.Read(path);
            var parse = Parser.Parse(text);
            Assert.Empty(parse.Diagnostics.Select(d => d.Message));

            // The file may use features the binder doesn't support yet, so the setup is read from the syntax.
            var items = parse.RuleSet.Items.Select(i => i.Value).ToList();
            var target = items.OfType<TargetSyntax>().FirstOrDefault()?.Framework.Value ?? TargetFrameworks.Default;
            var preludes = items.OfType<PreludeSyntax>().Select(p => new BoundPrelude(p.AssemblyName?.Value, p.Code.Value, p.Code.Span));
            var setup = ExampleSetup.Create(target, preludes);
            Assert.Empty(setup.Errors.Select(e => e.Error.ToString()));

            var problems = new List<string>();
            var count = 0;
            foreach (var (where, code) in CodeBlocks(parse.RuleSet, text))
            {
                count++;
                var errors = setup.Compilation.AddSyntaxTrees(ExampleSetup.Parse(code, "Example.cs")).GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"{d.Id} {d.GetMessage()} in '{d.Location.SourceTree?.GetText().GetSubText(d.Location.SourceSpan)}'")
                    .ToList();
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
            var examples = ruleSet.Selectors.SelectMany(f => f.Examples.Select(e => (Owner: $"selector {f.Name.Value}", Example: e)))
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
                    case NonexampleSyntax counter:
                        yield return (where, Unmark(counter.Code.Value));
                        break;
                }
            }

            var fixExamples = ruleSet.Rules.SelectMany(r => r.Bodies.SelectMany(b => b.Fixes).SelectMany(f => f.Examples).Select(e => (Owner: $"rule {r.Id.Value}", Example: e)));
            foreach (var (owner, fix) in fixExamples)
            {
                var line = text.Take(fix.Span.Start).Count(c => c == '\n') + 1;
                var where = $"{owner}, line {line}";
                // An `example N` refers to code already listed with the rule's examples.
                if (fix.Before is { } before)
                {
                    yield return (where, Unmark(before.Value));
                }


                // A fix that leaves a $todo produces code that compiles only once a person finishes it.
                if (!fix.After.Value.Contains("/* TODO("))
                {
                    yield return (where + " (becomes)", fix.After.Value);
                }
            }
        }

        private static string Unmark(string code) => Markup.Parse(code).Code;
    }
}
