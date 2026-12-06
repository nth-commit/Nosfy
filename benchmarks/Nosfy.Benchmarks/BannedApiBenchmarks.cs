using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nosfy.Benchmarks
{
    /// <summary>
    /// A corpus's diagnostics with one ban list, as a build reports them: the compiler's
    /// diagnostics and the analyzer's. Analyzer "Nosfy" is the analyzer generated from
    /// Banned/Banned.nosfy. "BannedApiAnalyzers" is Microsoft.CodeAnalysis.BannedApiAnalyzers
    /// reading Banned/BannedSymbols.txt. "None" compiles without an analyzer, the baseline the
    /// other rows add to. Each run gets a fresh copy of the compilation, so it binds the corpus again.
    /// </summary>
    [MemoryDiagnoser]
    public class BannedApiBenchmarks
    {
        private CSharpCompilation _compilation = null!;
        private ImmutableArray<DiagnosticAnalyzer> _analyzers;
        private AnalyzerOptions _options = null!;

        [ParamsSource(nameof(Corpora))]
        public string Corpus { get; set; } = "";

        [ParamsSource(nameof(AnalyzerNames))]
        public string Analyzer { get; set; } = "";

        public static IEnumerable<string> Corpora => Benchmarks.Corpus.Names;

        public static IEnumerable<string> AnalyzerNames => new[] { AnalyzerBenchmarks.None }.Concat(BannedApi.Tools);

        [GlobalSetup]
        public void Setup()
        {
            _compilation = Benchmarks.Corpus.Load(Corpus).Compilation;
            if (Analyzer != AnalyzerBenchmarks.None)
            {
                (_analyzers, _options) = BannedApi.Load(Analyzer);
            }
        }

        [Benchmark]
        public async Task<ImmutableArray<Diagnostic>> Diagnostics() =>
            _analyzers.IsDefaultOrEmpty
                ? _compilation.Clone().GetDiagnostics()
                : await _compilation.Clone().WithAnalyzers(_analyzers, _options).GetAllDiagnosticsAsync();
    }
}
