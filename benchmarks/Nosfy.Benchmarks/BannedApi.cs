using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Nosfy.Benchmarks
{
    /// <summary>
    /// The analyzers to compare on a ban list: Microsoft.CodeAnalysis.BannedApiAnalyzers with
    /// Banned/BannedSymbols.txt, and the analyzer generated from Banned/Banned.nosfy, which bans
    /// the same APIs.
    /// </summary>
    internal static class BannedApi
    {
        public const string Nosfy = "Nosfy";

        public const string BannedApiAnalyzers = "BannedApiAnalyzers";

        public static string[] Tools { get; } = { Nosfy, BannedApiAnalyzers };

        /// <summary>The ban list, as the AdditionalFiles item BannedApiAnalyzers reads.</summary>
        public static AdditionalText BannedSymbols { get; } = new TextFile(Repository.Path("benchmarks/Nosfy.Benchmarks/Banned/BannedSymbols.txt"));

        /// <summary>The analyzer for a tool, built or loaded once per call, and the options it reads.</summary>
        public static (ImmutableArray<DiagnosticAnalyzer> Analyzers, AnalyzerOptions Options) Load(string tool) => tool switch
        {
            Nosfy => (
                ImmutableArray.Create(RuleSetProject.Load(RuleSetProject.Banned).BuildAnalyzer()),
                new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty)),
            BannedApiAnalyzers => (
                LoadPackage(),
                new AnalyzerOptions(ImmutableArray.Create(BannedSymbols))),
            _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, null),
        };

        /// <summary>
        /// The package's C# analyzers, as the compiler loads them from analyzers/dotnet/cs: the
        /// banned symbol analyzer and the restricted internals analyzer. The project file copies
        /// them to BannedApiAnalyzers/ in the output.
        /// </summary>
        private static ImmutableArray<DiagnosticAnalyzer> LoadPackage()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "BannedApiAnalyzers", "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll");
            var analyzers = new AnalyzerFileReference(path, new Loader()).GetAnalyzers(LanguageNames.CSharp);
            return analyzers.IsEmpty
                ? throw new InvalidOperationException($"No analyzers in {path}.")
                : analyzers;
        }

        private sealed class Loader : IAnalyzerAssemblyLoader
        {
            public void AddDependencyLocation(string fullPath)
            {
            }

            public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
        }

        private sealed class TextFile : AdditionalText
        {
            private readonly SourceText _text;

            public TextFile(string path)
            {
                Path = path;
                _text = SourceText.From(File.ReadAllText(path));
            }

            public override string Path { get; }

            public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
        }
    }
}
