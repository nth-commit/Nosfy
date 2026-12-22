using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Nosfy.Compiler.Binding;
using Nosfy.Compiler.Language;
using Nosfy.ExampleRunner;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// Every code block in the samples compiles against its file's frameworks, packages and preludes, with
    /// stubs for the names its `assembly` items provide, as the example runner writes them. The runner
    /// checks only rules the compiler supports; this catches broken examples in the rest
    /// before those rules are supported.
    /// </summary>
    public class SampleExampleTests
    {
        public static TheoryData<string> Samples => new TheoryData<string>
        {
            "samples/Architecture.nosfy",
            "samples/Style.nosfy",
            "samples/Json.nosfy",
            "samples/Minimal/Rules/Minimal.nosfy",
        };

        [Theory]
        [MemberData(nameof(Samples))]
        public async Task Every_example_compiles_against_the_frameworks_packages_preludes_and_stubs(string path)
        {
            var text = Repository.Read(path);
            var parse = Parser.Parse(text);
            Assert.Empty(parse.Diagnostics.Select(d => d.Message));

            // The file may use features the binder doesn't support yet, so the setup is read from the syntax.
            var items = parse.File.Items.Select(i => i.Choice?.Value).ToList();
            var target = items.OfType<NosfyGrammar.TargetSyntax>().FirstOrDefault()?.String!.Text ?? TargetFrameworks.Default;
            var preludes = items.OfType<NosfyGrammar.PreludeSyntax>().Select(p => new BoundPrelude(p.PreludeAssembly?.String?.Text, p.CodeBlock!.Text, p.CodeBlock.Span));
            var packages = items.OfType<NosfyGrammar.PackageSyntax>().Select(p => new BoundPackage(p.Strings[0].Text, p.Strings[1].Text, p.Node.Span)).ToList();
            var restored = await new PackageRestore(PackageRestore.DefaultCacheDirectory).ResolveAsync(target, packages);
            Assert.Empty(restored.Errors.Select(e => e.ToString()));
            var frameworks = items.OfType<NosfyGrammar.FrameworkSyntax>().Select(f => f.String!.Text);
            var setup = ExampleSetup.Create(target, preludes, restored.Paths, frameworks);
            Assert.Empty(setup.Errors.Select(e => e.Error.ToString()));
            var aliases = AliasFacts.Of(items.OfType<NosfyGrammar.AliasSyntax>());
            var assemblies = AssemblyBinder.Bind(items.OfType<NosfyGrammar.AssemblySyntax>().Select(a => a.Node), aliases).Value;
            var named = preludes.Select(p => p.AssemblyName).OfType<string>().ToList();

            var problems = new List<string>();
            var count = 0;
            foreach (var (where, code) in CodeBlocks(parse.File, text))
            {
                count++;
                var tree = ExampleSetup.Parse(code, "Example.cs");
                var compilation = setup.Compilation.AddSyntaxTrees(tree);
                if (compilation.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)
                    && ProvidedStubs.For(compilation, tree, assemblies, named, ImmutableArray<BoundProvidedName>.Empty) is { IsEmpty: false } stubs)
                {
                    compilation = setup.Compilation.AddReferences(stubs).AddSyntaxTrees(tree);
                }

                var errors = compilation.GetDiagnostics()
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

        private static IEnumerable<(string Where, string Code)> CodeBlocks(NosfyGrammar.FileSyntax ruleSet, string text)
        {
            var examples = ruleSet.Selectors.SelectMany(f => f.Examples.Select(e => (Owner: $"selector {f.Identifier!.Text}", Example: e)))
                .Concat(ruleSet.Rules.SelectMany(r => r.Bodies.SelectMany(b => b.Examples).Select(e => (Owner: $"rule {r.Identifier!.Text}", Example: e))));
            foreach (var (owner, example) in examples)
            {
                var line = text.Take(example.Node.Span.Start).Count(c => c == '\n') + 1;
                var where = $"{owner}, line {line}";
                yield return (where, Unmark(example.CodeBlock!.Text));
            }

            var fixExamples = ruleSet.Rules.SelectMany(r => r.Bodies.SelectMany(b => b.Fixes).SelectMany(f => f.FixBody?.FixExamples ?? System.Array.Empty<NosfyGrammar.FixExampleSyntax>()).Select(e => (Owner: $"rule {r.Identifier!.Text}", Example: e)));
            foreach (var (owner, fix) in fixExamples)
            {
                var line = text.Take(fix.Node.Span.Start).Count(c => c == '\n') + 1;
                var where = $"{owner}, line {line}";
                // An `example N` refers to code already listed with the rule's examples.
                if (fix.Before is { } before)
                {
                    yield return (where, Unmark(before.Text));
                }


                // A fix that leaves a $todo produces code that compiles only once a person finishes it.
                if (!fix.After!.Value.Text.Contains("/* TODO("))
                {
                    yield return (where + " (becomes)", fix.After.Value.Text);
                }
            }
        }

        private static string Unmark(string code) => Markup.Parse(code).Code;
    }
}
