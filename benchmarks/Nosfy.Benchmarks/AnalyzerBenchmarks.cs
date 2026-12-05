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
    /// A corpus's diagnostics with each sample's generated analyzer, as a build reports them: the
    /// compiler's diagnostics and the analyzer's. RuleSet "None" compiles without an analyzer, the
    /// baseline the other rows add to. Each run gets a fresh copy of the compilation, so it binds
    /// the corpus again.
    /// </summary>
    [MemoryDiagnoser]
    public class AnalyzerBenchmarks
    {
        public const string None = "None";

        private CSharpCompilation _compilation = null!;
        private ImmutableArray<DiagnosticAnalyzer> _analyzers;

        [ParamsSource(nameof(Corpora))]
        public string Corpus { get; set; } = "";

        [ParamsSource(nameof(RuleSets))]
        public string RuleSet { get; set; } = "";

        public static IEnumerable<string> Corpora => Benchmarks.Corpus.Names;

        public static IEnumerable<string> RuleSets => new[] { None }.Concat(RuleSetProject.Names);

        [GlobalSetup]
        public void Setup()
        {
            _compilation = Benchmarks.Corpus.Load(Corpus).Compilation;
            _analyzers = RuleSet == None
                ? ImmutableArray<DiagnosticAnalyzer>.Empty
                : ImmutableArray.Create(RuleSetProject.Load(RuleSet).BuildAnalyzer());
        }

        [Benchmark]
        public async Task<ImmutableArray<Diagnostic>> Diagnostics() =>
            _analyzers.IsEmpty
                ? _compilation.Clone().GetDiagnostics()
                : await _compilation.Clone().WithAnalyzers(_analyzers).GetAllDiagnosticsAsync();
    }
}
