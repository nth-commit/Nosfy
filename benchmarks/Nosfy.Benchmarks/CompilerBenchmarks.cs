using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler;
using Nosfy.Compiler.Binding;
using Nosfy.Compiler.Generation;
using Nosfy.Compiler.Language;
using Token = Nosfy.Compiler.Language.NosfyGrammar.Token;

namespace Nosfy.Benchmarks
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
        private BoundRuleSet _bound = null!;

        [ParamsSource(nameof(RuleSets))]
        public string RuleSet { get; set; } = "";

        public static IEnumerable<string> RuleSets => RuleSetProject.Names;

        [GlobalSetup]
        public void Setup()
        {
            _project = RuleSetProject.Load(RuleSet);
            _source = SourceText.From(_project.Text);
            var result = NosfyGenerator.Compile(_project.Path, _project.Text, _project.Customs);
            _bound = result.RuleSet ?? throw new InvalidOperationException(
                $"{RuleSet} has errors:\n" + string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        }

        [Benchmark]
        public ImmutableArray<Token> Lex() => Lexer.Lex(_project.Text, new List<NosfyDiagnostic>());

        /// <summary>Lexes and parses.</summary>
        [Benchmark]
        public ParseResult Parse() => Parser.Parse(_project.Text);

        /// <summary>Lexes, parses and binds: binding runs inside Compile, on the tree it parses.</summary>
        [Benchmark]
        public BoundRuleSet? Bind() =>
            NosfyGrammar.Compile<BoundRuleSet>(_project.Text, new BindOptions(_project.ClassName, _project.Customs, Source: _source), sweep: true).Value;

        [Benchmark]
        public string Emit() => Emitter.Emit(_bound);

        /// <summary>Lexes, parses, binds and emits.</summary>
        [Benchmark(Baseline = true)]
        public string Full() => Emitter.Emit(NosfyGenerator.Compile(_project.Path, _project.Text, _project.Customs).RuleSet!);
    }
}
