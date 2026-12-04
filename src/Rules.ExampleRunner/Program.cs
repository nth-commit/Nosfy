using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Rules.Compiler.Language;

namespace Rules.ExampleRunner
{
    /// <summary>
    /// Usage: Rules.ExampleRunner --analyzer &lt;rule-set.dll&gt; &lt;file.rules&gt;...
    ///
    /// Compiles each example and counterexample in the rules files and runs the
    /// rule-set analyzer over it. An example must raise its rule: at exactly the
    /// [| marked |] spans when it has any, or at least once when it has none. A
    /// counterexample must not raise its rule. Failures print in MSBuild's
    /// canonical error format, located at the example in the rules file.
    /// </summary>
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            if (args.Length < 3 || args[0] != "--analyzer")
            {
                Console.Error.WriteLine("usage: Rules.ExampleRunner --analyzer <rule-set.dll> <file.rules>...");
                return 2;
            }

            var analyzers = LoadAnalyzers(Path.GetFullPath(args[1]));
            var runner = new ExampleRunner(analyzers, ExampleRunner.PlatformReferences());
            var failures = 0;
            var passed = 0;
            foreach (var path in args.Skip(2))
            {
                var result = await runner.RunFileAsync(Path.GetFullPath(path), File.ReadAllText(path));
                passed += result.Passed;
                foreach (var failure in result.Failures)
                {
                    Console.WriteLine(failure);
                    failures++;
                }
            }

            Console.WriteLine($"Rule examples: {passed} passed, {failures} failed.");
            return failures == 0 ? 0 : 1;
        }

        private static ImmutableArray<DiagnosticAnalyzer> LoadAnalyzers(string path)
        {
            var assembly = Assembly.LoadFrom(path);
            return assembly.GetTypes()
                .Where(t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t))
                .Where(t => t.GetCustomAttribute<DiagnosticAnalyzerAttribute>() != null)
                .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
                .ToImmutableArray();
        }
    }

    public sealed record FileResult(int Passed, ImmutableArray<string> Failures);

    public sealed class ExampleRunner
    {
        private const string FailureId = "RULES010";

        private readonly ImmutableArray<DiagnosticAnalyzer> _analyzers;
        private readonly ImmutableArray<MetadataReference> _references;

        public ExampleRunner(ImmutableArray<DiagnosticAnalyzer> analyzers, ImmutableArray<MetadataReference> references)
        {
            _analyzers = analyzers;
            _references = references;
        }

        /// <summary>The assemblies of the runtime the runner itself runs on.</summary>
        public static ImmutableArray<MetadataReference> PlatformReferences() =>
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll")
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToImmutableArray();

        public async Task<FileResult> RunFileAsync(string path, string text)
        {
            var source = SourceText.From(text);
            var failures = ImmutableArray.CreateBuilder<string>();
            var parse = Parser.Parse(text);
            if (parse.HasErrors)
            {
                // The generator reports these when the rule set builds; nothing to run.
                return new FileResult(0, failures.ToImmutable());
            }

            var passed = 0;
            foreach (var rule in parse.RuleSet.Rules)
            {
                var ruleAnalyzers = _analyzers
                    .Where(a => a.SupportedDiagnostics.Any(d => d.Id == rule.Id.Value))
                    .ToImmutableArray();
                if (ruleAnalyzers.IsEmpty)
                {
                    // Not generated: the rule uses a feature the compiler reported as unsupported.
                    continue;
                }

                // A rule's examples, or each case's, with the case named in failures.
                var groups = rule.Content switch
                {
                    RuleBodySyntax body => new[] { (Case: "", Examples: body.Examples) },
                    RuleCasesSyntax cases => cases.Cases
                        .Select((c, i) => (Case: $"case {i + 1} ", Examples: c.Body.Examples))
                        .ToArray(),
                };

                foreach (var (caseName, example) in groups.SelectMany(g => g.Examples.Select(e => (g.Case, e))))
                {
                    var failure = example switch
                    {
                        ViolationExampleSyntax violation => await CheckAsync(rule, ruleAnalyzers, violation.Code.Value, violation.Path?.Value, expectViolation: true),
                        CounterexampleSyntax counter => await CheckAsync(rule, ruleAnalyzers, counter.Code.Value, counter.Path?.Value, expectViolation: false),
                        FixExampleSyntax => null, // Fix examples need fixes, which the compiler doesn't generate yet.
                    };

                    if (failure == null)
                    {
                        if (example.Value is not FixExampleSyntax)
                        {
                            passed++;
                        }
                    }
                    else
                    {
                        var position = source.Lines.GetLinePosition(example.Span.Start);
                        failures.Add($"{path}({position.Line + 1},{position.Character + 1}): error {FailureId}: {rule.Id.Value} {caseName}{Describe(example)}: {failure}");
                    }
                }
            }

            return new FileResult(passed, failures.ToImmutable());
        }

        private static string Describe(ExampleSyntax example) => example switch
        {
            ViolationExampleSyntax { Label: { } label } => $"example \"{label.Value}\"",
            ViolationExampleSyntax => "example",
            CounterexampleSyntax { Label: { } label } => $"counterexample \"{label.Value}\"",
            CounterexampleSyntax => "counterexample",
            FixExampleSyntax => "example fix",
        };

        /// <returns>Why the example failed, or null when it passed.</returns>
        private async Task<string?> CheckAsync(
            RuleSyntax rule,
            ImmutableArray<DiagnosticAnalyzer> analyzers,
            string markedCode,
            string? path,
            bool expectViolation)
        {
            var (code, marked) = Markup.Parse(markedCode);
            if (!expectViolation && !marked.IsEmpty)
            {
                return "a counterexample can't mark spans with [| |]";
            }

            var id = rule.Id.Value;
            var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview), path ?? "Example.cs");
            var compilation = CSharpCompilation.Create(
                "Example",
                new[] { tree },
                _references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                    // Raise the rule whatever its default severity, so hidden and info rules are checked too.
                    .WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic> { [id] = ReportDiagnostic.Warn }));

            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (errors.Count > 0)
            {
                return "the code doesn't compile: " + string.Join("; ", errors.Take(3).Select(Format));
            }

            var reported = (await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync())
                .Where(d => d.Id == id)
                .OrderBy(d => d.Location.SourceSpan.Start)
                .ToList();

            if (!expectViolation)
            {
                return reported.Count == 0
                    ? null
                    : $"expected no {id}, but it was reported: " + string.Join("; ", reported.Select(Format));
            }

            if (marked.IsEmpty)
            {
                return reported.Count > 0 ? null : $"expected {id}, but it wasn't reported";
            }

            var actual = reported.Select(d => d.Location.SourceSpan).Distinct().ToList();
            if (actual.SequenceEqual(marked))
            {
                return null;
            }

            return $"expected {id} at {Spans(code, marked)}, but it was reported at {(actual.Count == 0 ? "no span" : Spans(code, actual))}";
        }

        private static string Format(Diagnostic diagnostic)
        {
            var position = diagnostic.Location.GetLineSpan().StartLinePosition;
            return $"({position.Line + 1},{position.Character + 1}) {diagnostic.Id} {diagnostic.GetMessage()}";
        }

        private static string Spans(string code, IEnumerable<TextSpan> spans) =>
            string.Join(", ", spans.Select(s => $"'{code.Substring(s.Start, s.Length)}' ({LineColumn(code, s.Start)})"));

        private static string LineColumn(string code, int position)
        {
            var line = SourceText.From(code).Lines.GetLinePosition(position);
            return $"{line.Line + 1},{line.Character + 1}";
        }
    }

    /// <summary>Strips [| |] span markers from example code and records where they were.</summary>
    public static class Markup
    {
        public static (string Code, ImmutableArray<TextSpan> Spans) Parse(string marked)
        {
            var code = new StringBuilder(marked.Length);
            var spans = ImmutableArray.CreateBuilder<TextSpan>();
            var start = -1;
            for (var i = 0; i < marked.Length; i++)
            {
                if (start < 0 && string.CompareOrdinal(marked, i, "[|", 0, 2) == 0)
                {
                    start = code.Length;
                    i++;
                }
                else if (start >= 0 && string.CompareOrdinal(marked, i, "|]", 0, 2) == 0)
                {
                    spans.Add(TextSpan.FromBounds(start, code.Length));
                    start = -1;
                    i++;
                }
                else
                {
                    code.Append(marked[i]);
                }
            }

            return (code.ToString(), spans.ToImmutable());
        }
    }
}
