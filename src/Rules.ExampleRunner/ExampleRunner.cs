using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Rules.Compiler;
using Rules.Compiler.Binding;
using Rules.Compiler.Language;
using Rules.Engine;

namespace Rules.ExampleRunner
{
    /// <summary>A problem the runner found, placed in the rules file.</summary>
    /// <param name="Id">RULES010 for a failed example, RULES011 for a name that doesn't resolve, or a C# compiler error ID.</param>
    public sealed record RunnerDiagnostic(string Path, TextSpan Span, LinePosition Start, string Id, string Message)
    {
        /// <summary>MSBuild's canonical error format, so a build shows it at its place in the rules file.</summary>
        public override string ToString() => $"{Path}({Start.Line + 1},{Start.Character + 1}): error {Id}: {Message}";
    }

    /// <summary>A diagnostic a rule's analyzer reported in one of its examples, placed in the rules file.</summary>
    public sealed record ExampleReport(TextSpan Span, string Id, DiagnosticSeverity Severity, string Message);

    /// <param name="Passed">Examples and counterexamples that passed.</param>
    /// <param name="Failed">Examples and counterexamples that ran and failed, by compile error or by the check.</param>
    /// <param name="Failures">Every problem found, in the examples or before them.</param>
    /// <param name="Reports">Everything the analyzers reported in examples, passing or not.</param>
    public sealed record FileResult(int Passed, int Failed, ImmutableArray<RunnerDiagnostic> Failures, ImmutableArray<ExampleReport> Reports);

    /// <summary>
    /// Checks a rules file against the analyzer built from it, in three stages. Each stage
    /// runs only when the one before it passed, since its errors would only repeat them:
    /// <list type="number">
    /// <item>The preludes compile against the examples target.</item>
    /// <item>Each `using` names a namespace (or, for an alias, a namespace or type), and each
    /// name in a rule resolves to one type or member.</item>
    /// <item>Each example compiles and raises its rule where marked; each counterexample
    /// doesn't. A rule with a name that didn't resolve skips this stage.</item>
    /// </list>
    /// A file with compile errors (RULES001-RULES003) is left to the rules compiler, which reports them.
    /// </summary>
    public sealed class ExampleRunner
    {
        private const string FailureId = "RULES010";
        private const string NameId = "RULES011";

        private readonly ImmutableArray<DiagnosticAnalyzer> _analyzers;

        public ExampleRunner(ImmutableArray<DiagnosticAnalyzer> analyzers) => _analyzers = analyzers;

        public Task<FileResult> RunFileAsync(string path, string text) => new FileRun(this, path, SourceText.From(text)).RunAsync();

        /// <summary>The state of one file's run.</summary>
        private sealed class FileRun
        {
            private readonly ExampleRunner _runner;
            private readonly string _path;
            private readonly SourceText _source;
            private readonly ImmutableArray<RunnerDiagnostic>.Builder _failures = ImmutableArray.CreateBuilder<RunnerDiagnostic>();
            private readonly ImmutableArray<ExampleReport>.Builder _reports = ImmutableArray.CreateBuilder<ExampleReport>();
            private int _passed;
            private int _failed;

            public FileRun(ExampleRunner runner, string path, SourceText source)
            {
                _runner = runner;
                _path = path;
                _source = source;
            }

            public async Task<FileResult> RunAsync()
            {
                var compiled = RulesGenerator.Compile(_source.ToString());
                if (compiled.RuleSet is { } ruleSet)
                {
                    await RunAsync(compiled.Syntax, ruleSet);
                }

                return new FileResult(_passed, _failed, _failures.ToImmutable(), _reports.ToImmutable());
            }

            private async Task RunAsync(RuleSetSyntax syntax, BoundRuleSet ruleSet)
            {
                var setup = ExampleSetup.Create(ruleSet.Examples.Target, ruleSet.Examples.Preludes);
                foreach (var (prelude, error) in setup.Errors)
                {
                    var name = prelude.AssemblyName is { } assembly ? $"prelude \"{assembly}\"" : "prelude";
                    Fail(MapToPrelude(error.Location, prelude), error.Id, $"{name}: {error.GetMessage()}");
                }

                if (!setup.Errors.IsEmpty || !CheckUsings(setup, ruleSet.Examples))
                {
                    return;
                }

                var unresolved = new HashSet<string>(ruleSet.Rules.Where(r => !CheckNames(setup, ruleSet.Examples, r)).Select(r => r.Id));
                foreach (var rule in syntax.Rules.Where(r => !unresolved.Contains(r.Id.Value)))
                {
                    await RunExamplesAsync(setup, rule);
                }
            }

            /// <returns>Whether every `using` names something the examples can see.</returns>
            private bool CheckUsings(ExampleSetup setup, BoundExamples examples)
            {
                var ok = true;
                foreach (var directive in examples.Usings)
                {
                    var found = IsNamespace(setup.Compilation, directive.Name) ||
                        (directive.Alias != null && SymbolResolver.Resolve(setup.Compilation, directive.Name).Any(s => s is INamedTypeSymbol));
                    if (!found)
                    {
                        var what = directive.Alias == null ? "a namespace" : "a namespace or type";
                        Fail(directive.NameSpan, NameId, $"'{directive.Name}' isn't {what} in {Where(examples)}");
                        ok = false;
                    }
                }

                return ok;
            }

            /// <returns>Whether every name in the rule resolves to one type or member.</returns>
            private bool CheckNames(ExampleSetup setup, BoundExamples examples, BoundRule rule)
            {
                var ok = true;
                foreach (var symbol in Symbols(rule.Effect))
                {
                    var written = _source.ToString(symbol.Span);
                    if (!SymbolResolver.Resolve(setup.Compilation, symbol.Reference).IsEmpty)
                    {
                        continue;
                    }

                    var candidates = symbol.Imports
                        .SelectMany(import => SymbolResolver.ResolveImported(setup.Compilation, import, symbol.Reference).Take(1))
                        .Select(s => s.ToDisplayString())
                        .Distinct()
                        .ToList();
                    if (candidates.Count == 1)
                    {
                        continue;
                    }

                    ok = false;
                    if (candidates.Count > 1)
                    {
                        Fail(symbol.Span, NameId, $"'{written}' is ambiguous between {string.Join(" and ", candidates)}; write the full name");
                    }
                    else
                    {
                        var imports = symbol.Imports.IsEmpty ? "" : $", directly or through 'using {string.Join("', 'using ", symbol.Imports)}'";
                        Fail(symbol.Span, NameId, $"'{written}' doesn't name a type or member in {Where(examples)}{imports}");
                    }
                }

                return ok;
            }

            private async Task RunExamplesAsync(ExampleSetup setup, RuleSyntax rule)
            {
                var analyzers = _runner._analyzers
                    .Where(a => a.SupportedDiagnostics.Any(d => d.Id == rule.Id.Value))
                    .ToImmutableArray();
                if (analyzers.IsEmpty)
                {
                    // Not part of the analyzer under test.
                    return;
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
                    var name = $"{rule.Id.Value} {caseName}{Describe(example)}";
                    bool? passed = example switch
                    {
                        ViolationExampleSyntax violation => await CheckAsync(setup, rule.Id.Value, name, analyzers, violation.Code, violation.Path?.Value, expectViolation: true, example.Span),
                        CounterexampleSyntax counter => await CheckAsync(setup, rule.Id.Value, name, analyzers, counter.Code, counter.Path?.Value, expectViolation: false, example.Span),
                        FixExampleSyntax => null, // Fix examples need fixes, which the compiler doesn't generate yet.
                    };

                    if (passed == true)
                    {
                        _passed++;
                    }
                    else if (passed == false)
                    {
                        _failed++;
                    }
                }
            }

            /// <returns>Whether the example passed.</returns>
            private async Task<bool> CheckAsync(
                ExampleSetup setup,
                string id,
                string name,
                ImmutableArray<DiagnosticAnalyzer> analyzers,
                Token block,
                string? path,
                bool expectViolation,
                TextSpan exampleSpan)
            {
                var marked = Markup.Parse(block.Value);
                if (!expectViolation && !marked.Spans.IsEmpty)
                {
                    Fail(exampleSpan, FailureId, $"{name}: a counterexample can't mark spans with [| |]");
                    return false;
                }

                var tree = ExampleSetup.Parse(marked.Code, path ?? "Example.cs");
                var compilation = setup.Compilation
                    .AddSyntaxTrees(tree)
                    // Raise the rule whatever its default severity, so hidden and info rules are checked too.
                    .WithOptions(setup.Compilation.Options.WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic> { [id] = ReportDiagnostic.Warn }));

                var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
                foreach (var error in errors)
                {
                    var span = setup.PreludeOf(error.Location.SourceTree) is { } prelude
                        ? MapToPrelude(error.Location, prelude)
                        : MapToExample(error.Location, tree, marked, block);
                    Fail(span, error.Id, $"{name}: {error.GetMessage()}");
                }

                if (errors.Count > 0)
                {
                    return false;
                }

                var reported = (await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync())
                    .Where(d => d.Id == id)
                    .OrderBy(d => d.Location.SourceSpan.Start)
                    .ToList();
                foreach (var diagnostic in reported)
                {
                    _reports.Add(new ExampleReport(
                        MapToExample(diagnostic.Location, tree, marked, block),
                        diagnostic.Id,
                        diagnostic.Descriptor.DefaultSeverity,
                        diagnostic.GetMessage()));
                }

                var failure = Judge(id, marked, reported, expectViolation);
                if (failure != null)
                {
                    Fail(exampleSpan, FailureId, $"{name}: {failure}");
                }

                return failure == null;
            }

            /// <returns>Why the example failed, or null when it passed.</returns>
            private static string? Judge(string id, MarkedCode marked, List<Diagnostic> reported, bool expectViolation)
            {
                if (!expectViolation)
                {
                    return reported.Count == 0
                        ? null
                        : $"expected no {id}, but it was reported: " + string.Join("; ", reported.Select(Format));
                }

                if (marked.Spans.IsEmpty)
                {
                    return reported.Count > 0 ? null : $"expected {id}, but it wasn't reported";
                }

                var actual = reported.Select(d => d.Location.SourceSpan).Distinct().ToList();
                if (actual.SequenceEqual(marked.Spans))
                {
                    return null;
                }

                return $"expected {id} at {Spans(marked.Code, marked.Spans)}, but it was reported at {(actual.Count == 0 ? "no span" : Spans(marked.Code, actual))}";
            }

            private void Fail(TextSpan span, string id, string message) =>
                _failures.Add(new RunnerDiagnostic(_path, span, _source.Lines.GetLinePosition(span.Start), id, message));

            /// <summary>Places a location in a prelude's source at the same text in the rules file.</summary>
            private TextSpan MapToPrelude(Location location, BoundPrelude prelude) =>
                location.IsInSource
                    ? CodeBlocks.ToFile(_source, prelude.CodeSpan, location.GetLineSpan().Span)
                    : new TextSpan(prelude.CodeSpan.Start, 3);

            /// <summary>Places a location in an example's source at the same text in the rules file, markers and all.</summary>
            private TextSpan MapToExample(Location location, SyntaxTree tree, MarkedCode marked, Token block)
            {
                if (location.SourceTree != tree)
                {
                    return new TextSpan(block.Span.Start, 3);
                }

                var inMarked = marked.ToMarked(location.SourceSpan);
                var lines = SourceText.From(block.Value).Lines.GetLinePositionSpan(inMarked);
                return CodeBlocks.ToFile(_source, block.Span, lines);
            }

            private static string Where(BoundExamples examples) =>
                examples.Preludes.IsEmpty
                    ? $"the examples' references ({examples.Target})"
                    : $"the examples' references ({examples.Target}) or preludes";
        }

        private static IEnumerable<BoundSymbolPredicate> Symbols(BoundEffect effect) => effect switch
        {
            BoundForbidUse forbid => Symbols(forbid.Target),
        };

        private static IEnumerable<BoundSymbolPredicate> Symbols(BoundPredicate predicate) => predicate switch
        {
            BoundSymbolPredicate symbol => new[] { symbol },
            BoundOrPredicate or => or.Operands.SelectMany(Symbols),
            BoundAndPredicate and => and.Operands.SelectMany(Symbols),
            BoundNotPredicate not => Symbols(not.Operand),
        };

        private static bool IsNamespace(Compilation compilation, string name)
        {
            INamespaceSymbol? current = compilation.GlobalNamespace;
            foreach (var part in name.Split('.'))
            {
                current = current.GetNamespaceMembers().FirstOrDefault(n => n.Name == part);
                if (current == null)
                {
                    return false;
                }
            }

            return true;
        }

        private static string Describe(ExampleSyntax example) => example switch
        {
            ViolationExampleSyntax { Label: { } label } => $"example \"{label.Value}\"",
            ViolationExampleSyntax => "example",
            CounterexampleSyntax { Label: { } label } => $"counterexample \"{label.Value}\"",
            CounterexampleSyntax => "counterexample",
            FixExampleSyntax => "example fix",
        };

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
}
