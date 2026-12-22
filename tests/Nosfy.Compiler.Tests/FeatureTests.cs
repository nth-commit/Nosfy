using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Binding;
using VerifyTests;
using static VerifyXunit.Verifier;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// End-to-end snapshots of the DSL, one folder per feature under Features/. Each .nosfy
    /// file goes through the pipeline a rule-set build runs: the generator compiles it, the
    /// generated analyzer is built with the engine, and the example runner checks the file.
    /// Verify keeps the outcome in X.verified.txt beside X.nosfy: every diagnostic drawn under
    /// the line it points at, what the analyzer reported in rule examples, what each selector
    /// matched in its examples, and how many examples passed.
    ///
    /// A changed outcome fails the test and writes X.received.txt, which Verify opens in a
    /// diff tool. Accept it there, or run the tests with UPDATE_SNAPSHOTS=1 to accept every
    /// change at once.
    /// </summary>
    public class FeatureTests
    {
        private const string Folder = "tests/Nosfy.Compiler.Tests/Features";

        public static TheoryData<string> Cases()
        {
            var root = Repository.Path(Folder);
            var data = new TheoryData<string>();
            foreach (var file in Directory.GetFiles(root, "*.nosfy", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
            {
                data.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
            }

            return data;
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public async Task Matches_its_snapshot(string name)
        {
            var path = Repository.Path(Path.Combine(Folder, name));
            var text = File.ReadAllText(path);

            // Features/Custom/Valid.nosfy builds with Features/Custom/Valid.cs, as a rules project with its own code.
            var codePath = Path.ChangeExtension(path, ".cs");
            var code = File.Exists(codePath) ? new[] { File.ReadAllText(codePath) } : null;

            var actual = await Snapshot(Path.GetFileName(path), text, code);

            // Beside the case: Features/Alias/Valid.nosfy -> Features/Alias/Valid.verified.txt.
            await Verify(actual)
                .UseDirectory(Path.Combine("Features", Path.GetDirectoryName(name)!))
                .UseFileName(Path.GetFileNameWithoutExtension(name));
        }

        [Fact]
        public void Every_feature_folder_has_a_passing_case()
        {
            var root = Repository.Path(Folder);
            var missing = Directory.GetDirectories(root)
                .Where(d => Path.GetFileName(d) != "Unsupported")
                .Where(d => !File.Exists(Path.Combine(d, "Valid.nosfy")))
                .Select(Path.GetFileName)
                .ToList();

            Assert.True(missing.Count == 0, "Feature folders without a Valid.nosfy: " + string.Join(", ", missing));
        }

        /// <summary>The feature cases' project RootNamespace, which a case without a `namespace` line takes.</summary>
        internal const string RootNamespace = "Contoso.Features";

        /// <summary>Runs the pipeline over one rules file and renders the outcome.</summary>
        internal static async Task<string> Snapshot(string fileName, string text, IReadOnlyList<string>? code = null)
        {
            var source = SourceText.From(text);
            var entries = new List<string>();

            var (generated, diagnostics) = GeneratorTests.GenerateText(fileName, text, code, RootNamespace);
            foreach (var diagnostic in diagnostics.OrderBy(d => d.Location.SourceSpan.Start))
            {
                entries.Add(Entry(source, diagnostic.Location.SourceSpan, $"{Severity(diagnostic.Severity)} {diagnostic.Id}", diagnostic.GetMessage()));
            }

            string summary;
            if (generated.IsEmpty)
            {
                summary = "No analyzer generated.";
            }
            else
            {
                var analyzer = GeneratorTests.BuildAnalyzerFromText(fileName, text, code, RootNamespace);
                var result = await new ExampleRunner.ExampleRunner(ImmutableArray.Create(analyzer), RootNamespace, TestPackages.Restore).RunFileAsync(fileName, text);
                foreach (var failure in result.Failures.OrderBy(f => f.Span.Start))
                {
                    entries.Add(Entry(source, failure.Span, $"{(failure.IsWarning ? "warning" : "error")} {failure.Id}", failure.Message));
                }

                foreach (var report in result.Reports.OrderBy(r => r.Span.Start))
                {
                    entries.Add(Entry(source, report.Span, $"reported {report.Id} ({Severity(report.Severity)})", report.Message));
                }

                foreach (var fix in result.Fixes.OrderBy(f => f.Span.Start))
                {
                    entries.Add(Entry(source, fix.Span, $"fixed {fix.Id}", fix.Title));
                }

                foreach (var match in result.Matches.OrderBy(m => m.Span.Start))
                {
                    entries.Add(Entry(source, match.Span, $"matched {match.Selector}", match.Symbol));
                }

                summary = $"Examples: {result.Passed} passed, {result.Failed} failed.";
            }

            return string.Join("\n", entries.Append(summary)) + "\n";
        }

        private static string Severity(DiagnosticSeverity severity) => severity.ToString().ToLowerInvariant();

        /// <summary>One diagnostic: a heading, then the line it points at, underlined.</summary>
        private static string Entry(SourceText source, TextSpan span, string kind, string message)
        {
            var start = source.Lines.GetLinePosition(span.Start);
            var line = source.Lines[start.Line];
            var lineText = line.ToString().Replace('\t', ' ');
            var length = Math.Max(1, Math.Min(span.End, line.End) - span.Start);
            var number = (start.Line + 1).ToString().PadLeft(4);

            var entry = new StringBuilder();
            entry.Append($"{kind} ({start.Line + 1},{start.Character + 1}): {message}\n");
            entry.Append($"{number} | {lineText}\n");
            entry.Append($"{new string(' ', number.Length)} | {new string(' ', start.Character)}{new string('^', length)}\n");
            return entry.ToString();
        }
    }

    internal static class VerifySetup
    {
        [ModuleInitializer]
        internal static void Initialize()
        {
            // Plain UTF-8, so the snapshots diff cleanly and match the .nosfy files.
            VerifierSettings.UseUtf8NoBom();

            if (Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS") == "1")
            {
                VerifierSettings.AutoVerify();
            }
        }
    }

    /// <summary>The example runner and the rules compiler agree on the targets and the shared frameworks.</summary>
    public class TargetTests
    {
        [Fact]
        public void The_runner_has_references_for_every_target_the_compiler_accepts()
        {
            Assert.Equal(TargetFrameworks.Supported.ToArray(), ExampleRunner.ReferenceAssemblies.Targets.ToArray());
        }

        [Fact]
        public void The_runner_has_references_for_every_framework_the_compiler_accepts()
        {
            Assert.Equal(SharedFrameworks.Supported.ToArray(), ExampleRunner.ReferenceAssemblies.Frameworks.ToArray());
            Assert.Equal(SharedFrameworks.Targets.ToArray(), ExampleRunner.ReferenceAssemblies.FrameworkTargets.ToArray());
        }

        [Theory]
        [InlineData("net8.0")]
        [InlineData("net9.0")]
        [InlineData("net10.0")]
        [InlineData("net11.0")]
        public void Each_target_compiles_code_against_ASP_NET_Core(string target)
        {
            var setup = ExampleRunner.ExampleSetup.Create(target, Array.Empty<BoundPrelude>(), frameworks: new[] { "Microsoft.AspNetCore.App" });

            var errors = setup.Compilation
                .AddSyntaxTrees(ExampleRunner.ExampleSetup.Parse("public class C : Microsoft.AspNetCore.Mvc.ControllerBase { public object M() => new System.Collections.Generic.List<int>(); }", "C.cs"))
                .GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error);

            Assert.Empty(errors);
        }

        [Theory]
        [InlineData("netstandard2.0")]
        [InlineData("netstandard2.1")]
        [InlineData("net472")]
        [InlineData("net8.0")]
        [InlineData("net9.0")]
        [InlineData("net10.0")]
        [InlineData("net11.0")]
        public void Each_target_compiles_code_against_its_own_references(string target)
        {
            var setup = ExampleRunner.ExampleSetup.Create(target, Array.Empty<BoundPrelude>());

            var errors = setup.Compilation
                .AddSyntaxTrees(ExampleRunner.ExampleSetup.Parse("public class C { public object M() => new System.Collections.Generic.List<int>(); }", "C.cs"))
                .GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error);

            Assert.Empty(errors);
        }
    }
}
