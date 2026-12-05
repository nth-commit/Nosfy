using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nosfy.Benchmarks
{
    /// <summary>
    /// For each corpus and rule set: what the generated analyzer reports, and the time Roslyn
    /// measures inside the analyzer's callbacks. That time leaves out binding the corpus, which the
    /// benchmarks include. Each analysis runs <see cref="Runs"/> times; the table shows the fastest.
    /// </summary>
    internal static class Report
    {
        private const int Runs = 5;

        public static async Task RunAsync()
        {
            foreach (var corpusName in Corpus.Names)
            {
                var corpus = Corpus.Load(corpusName);
                var errors = corpus.Compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
                Console.WriteLine($"## {corpus.Name}: {corpus.Files} files, {corpus.Lines} lines, {errors.Count} compile errors");
                foreach (var error in errors)
                {
                    Console.WriteLine($"- {error}");
                }

                Console.WriteLine();
                Console.WriteLine("| Rule set | Analyzer time (ms) | Diagnostics | By ID |");
                Console.WriteLine("|---|---:|---:|---|");

                foreach (var ruleSet in RuleSetProject.Names)
                {
                    var analyzer = RuleSetProject.Load(ruleSet).BuildAnalyzer();
                    var fastest = TimeSpan.MaxValue;
                    var diagnostics = ImmutableArray<Diagnostic>.Empty;
                    for (var i = 0; i < Runs; i++)
                    {
                        var analysis = corpus.Compilation.Clone().WithAnalyzers(
                            ImmutableArray.Create(analyzer),
                            new CompilationWithAnalyzersOptions(new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty), onAnalyzerException: null, concurrentAnalysis: false, logAnalyzerExecutionTime: true));
                        diagnostics = await analysis.GetAnalyzerDiagnosticsAsync();
                        var telemetry = await analysis.GetAnalyzerTelemetryInfoAsync(analyzer, default);
                        fastest = telemetry.ExecutionTime < fastest ? telemetry.ExecutionTime : fastest;
                    }

                    var byId = string.Join(", ", diagnostics.GroupBy(d => d.Id).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
                    Console.WriteLine($"| {ruleSet} | {fastest.TotalMilliseconds:F1} | {diagnostics.Length} | {byId} |");
                }

                Console.WriteLine();
            }
        }
    }
}
