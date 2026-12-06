using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nosfy.Benchmarks
{
    /// <summary>
    /// For each corpus and analyzer: what the analyzer reports, and the time Roslyn measures inside
    /// the analyzer's callbacks. That time leaves out binding the corpus, which the benchmarks
    /// include. Each analysis runs <see cref="Runs"/> times; the table shows the fastest. The
    /// analyzers are the samples' rule sets, then the two analyzers of <see cref="BannedApi"/>,
    /// with the lines one flags and the other doesn't.
    /// </summary>
    internal static class Report
    {
        private const int Runs = 5;

        /// <summary>How many of the diagnostics only one ban analyzer reports to list.</summary>
        private const int Listed = 10;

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
                    var analyzers = ImmutableArray.Create(RuleSetProject.Load(ruleSet).BuildAnalyzer());
                    var (time, diagnostics) = await AnalyzeAsync(corpus, analyzers, new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty));
                    Console.WriteLine($"| {ruleSet} | {time.TotalMilliseconds:F1} | {diagnostics.Length} | {ById(diagnostics)} |");
                }

                Console.WriteLine();
                await CompareBannedAsync(corpus);
            }
        }

        /// <summary>
        /// The two ban analyzers on one corpus. Nosfy reports on the name and BannedApiAnalyzers on
        /// the whole operation, so a diagnostic matches one of the other analyzer's when their
        /// spans overlap.
        /// </summary>
        private static async Task CompareBannedAsync(Corpus corpus)
        {
            Console.WriteLine("Banned APIs:");
            Console.WriteLine();
            Console.WriteLine("| Analyzer | Analyzer time (ms) | Diagnostics | Unmatched | By ID |");
            Console.WriteLine("|---|---:|---:|---:|---|");

            var results = new List<(string Tool, TimeSpan Time, ImmutableArray<Diagnostic> Diagnostics)>();
            foreach (var tool in BannedApi.Tools)
            {
                var (analyzers, options) = BannedApi.Load(tool);
                var (time, diagnostics) = await AnalyzeAsync(corpus, analyzers, options);
                results.Add((tool, time, diagnostics));
            }

            var unmatched = results.ToDictionary(
                r => r.Tool,
                r => r.Diagnostics.Where(d => !results.Where(o => o.Tool != r.Tool).SelectMany(o => o.Diagnostics).Any(o => Overlap(d, o))).ToList());
            foreach (var (tool, time, diagnostics) in results)
            {
                Console.WriteLine($"| {tool} | {time.TotalMilliseconds:F1} | {diagnostics.Length} | {unmatched[tool].Count} | {ById(diagnostics)} |");
            }

            Console.WriteLine();
            foreach (var (tool, list) in unmatched.Where(u => u.Value.Count > 0))
            {
                Console.WriteLine($"Only {tool} reports{(list.Count > Listed ? $", the first {Listed} of {list.Count}" : "")}:");
                foreach (var diagnostic in list.OrderBy(d => d.Location.SourceTree?.FilePath, StringComparer.Ordinal).ThenBy(d => d.Location.SourceSpan.Start).Take(Listed))
                {
                    Console.WriteLine($"- {Line(diagnostic)}: {diagnostic.GetMessage()}");
                }

                Console.WriteLine();
            }
        }

        private static bool Overlap(Diagnostic a, Diagnostic b) =>
            a.Location.SourceTree == b.Location.SourceTree && a.Location.SourceSpan.IntersectsWith(b.Location.SourceSpan);

        private static async Task<(TimeSpan Time, ImmutableArray<Diagnostic> Diagnostics)> AnalyzeAsync(Corpus corpus, ImmutableArray<DiagnosticAnalyzer> analyzers, AnalyzerOptions options)
        {
            var fastest = TimeSpan.MaxValue;
            var diagnostics = ImmutableArray<Diagnostic>.Empty;
            for (var i = 0; i < Runs; i++)
            {
                var analysis = corpus.Compilation.Clone().WithAnalyzers(
                    analyzers,
                    new CompilationWithAnalyzersOptions(options, onAnalyzerException: null, concurrentAnalysis: false, logAnalyzerExecutionTime: true));
                diagnostics = await analysis.GetAnalyzerDiagnosticsAsync();
                var time = TimeSpan.Zero;
                foreach (var analyzer in analyzers)
                {
                    time += (await analysis.GetAnalyzerTelemetryInfoAsync(analyzer, default)).ExecutionTime;
                }

                fastest = time < fastest ? time : fastest;
            }

            return (fastest, diagnostics);
        }

        private static string ById(ImmutableArray<Diagnostic> diagnostics) =>
            string.Join(", ", diagnostics.GroupBy(d => d.Id).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));

        private static string Line(Diagnostic diagnostic)
        {
            var span = diagnostic.Location.GetLineSpan();
            return $"{Path.GetRelativePath(Repository.Root, span.Path)}:{span.StartLinePosition.Line + 1}";
        }
    }
}
