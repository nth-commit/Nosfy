using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis.Text;
using Rules.Compiler;
using Rules.Compiler.Binding;
using Rules.Compiler.Generation;
using Rules.Compiler.Language;
using Token = Rules.Compiler.Language.RulesGrammar.Token;

namespace Rules.Benchmarks
{
    /// <summary>
    /// The rules compiler's stages on each sample rules file, from text to generated C#. Each stage
    /// starts from the previous stage's output, made once in setup. <see cref="Full"/> runs them
    /// all, as the generator does for one file.
    /// </summary>
    [MemoryDiagnoser]
    public class CompilerBenchmarks
    {
        private RuleSetProject _project = null!;
        private SourceText _source = null!;
        private ParseResult _parse = null!;
        private BoundRuleSet _bound = null!;

        [ParamsSource(nameof(RuleSets))]
        public string RuleSet { get; set; } = "";

        public static IEnumerable<string> RuleSets => RuleSetProject.Names;

        [GlobalSetup]
        public void Setup()
        {
            _project = RuleSetProject.Load(RuleSet);
            _source = SourceText.From(_project.Text);
            _parse = Parser.Parse(_project.Text);
            var result = RulesGenerator.Compile(_project.Path, _project.Text, _project.Customs);
            _bound = result.RuleSet ?? throw new InvalidOperationException(
                $"{RuleSet} has errors:\n" + string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        }

        [Benchmark]
        public ImmutableArray<Token> Lex() => Lexer.Lex(_project.Text, new List<RulesDiagnostic>());

        /// <summary>Lexes and parses.</summary>
        [Benchmark]
        public ParseResult Parse() => Parser.Parse(_project.Text);

        [Benchmark]
        public (BoundRuleSet?, ImmutableArray<RulesDiagnostic>) Bind() =>
            Binder.Bind(_parse.RuleSet, _project.ClassName, _project.Customs, source: _source);

        [Benchmark]
        public string Emit() => Emitter.Emit(_bound);

        /// <summary>Lexes, parses, binds and emits.</summary>
        [Benchmark(Baseline = true)]
        public string Full() => Emitter.Emit(RulesGenerator.Compile(_project.Path, _project.Text, _project.Customs).RuleSet!);
    }
}
