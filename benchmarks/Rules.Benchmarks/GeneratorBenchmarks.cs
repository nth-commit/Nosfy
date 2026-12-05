using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Rules.Compiler;

namespace Rules.Benchmarks
{
    /// <summary>
    /// The incremental generator as the C# compiler and the IDE run it, over each sample's rules
    /// project. Each run gets a fresh copy of the compilation, so reading the `custom` methods binds
    /// the project's declarations again, as it would after a real edit.
    /// </summary>
    [MemoryDiagnoser]
    public class GeneratorBenchmarks
    {
        private CSharpCompilation _compilation = null!;
        private CSharpCompilation _editedCompilation = null!;
        private AdditionalText _rules = null!;
        private AdditionalText _editedRules = null!;
        private GeneratorDriver _warm = null!;

        [ParamsSource(nameof(RuleSets))]
        public string RuleSet { get; set; } = "";

        public static IEnumerable<string> RuleSets => RuleSetProject.Names;

        [GlobalSetup]
        public void Setup()
        {
            var project = RuleSetProject.Load(RuleSet);
            _compilation = project.Compilation;
            _rules = new RulesText(project.Path, project.Text);
            _editedRules = new RulesText(project.Path, project.Text + "\n// edited\n");

            // A comment added to the project's last C# file: the generator reads the `custom` methods again,
            // finds them unchanged, and keeps the rules file's output.
            var last = _compilation.SyntaxTrees.Last();
            _editedCompilation = _compilation.ReplaceSyntaxTree(last, last.WithChangedText(SourceText.From(last.ToString() + "\n// edited\n")));

            _warm = Driver(_rules).RunGenerators(_compilation);
            var result = _warm.GetRunResult();
            if (!result.Diagnostics.IsEmpty || result.GeneratedTrees.Length != 1)
            {
                throw new InvalidOperationException($"{RuleSet} doesn't generate cleanly:\n" + string.Join("\n", result.Diagnostics));
            }
        }

        /// <summary>The first run, as in a command-line build.</summary>
        [Benchmark(Baseline = true)]
        public GeneratorDriver FirstRun() => Driver(_rules).RunGenerators(_compilation.Clone());

        /// <summary>A rerun after an edit to the rules file, as on a keystroke in the IDE.</summary>
        [Benchmark]
        public GeneratorDriver RulesFileEdit() => _warm.ReplaceAdditionalText(_rules, _editedRules).RunGenerators(_compilation);

        /// <summary>A rerun after an edit to the project's C#, which leaves the rules file alone.</summary>
        [Benchmark]
        public GeneratorDriver CSharpEdit() => _warm.RunGenerators(_editedCompilation.Clone());

        private static GeneratorDriver Driver(AdditionalText rules) =>
            CSharpGeneratorDriver.Create(
                new[] { new RulesGenerator().AsSourceGenerator() },
                ImmutableArray.Create(rules),
                References.ParseOptions);

        private sealed class RulesText : AdditionalText
        {
            private readonly SourceText _text;

            public RulesText(string path, string text)
            {
                Path = path;
                _text = SourceText.From(text);
            }

            public override string Path { get; }

            public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
        }
    }
}
