using System;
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

    /// <summary>A symbol a filter matched in one of its examples, placed in the rules file.</summary>
    /// <param name="Symbol">The symbol's kind and name, e.g. "class Contoso.Orders.OrdersController".</param>
    public sealed record FilterMatch(TextSpan Span, string Filter, string Symbol);

    /// <param name="Passed">Examples and counterexamples that passed.</param>
    /// <param name="Failed">Examples and counterexamples that ran and failed, by compile error or by the check.</param>
    /// <param name="Failures">Every problem found, in the examples or before them.</param>
    /// <param name="Reports">Everything the analyzers reported in rule examples, passing or not.</param>
    /// <param name="Matches">Everything the filters matched in filter examples, passing or not.</param>
    public sealed record FileResult(
        int Passed,
        int Failed,
        ImmutableArray<RunnerDiagnostic> Failures,
        ImmutableArray<ExampleReport> Reports,
        ImmutableArray<FilterMatch> Matches);

    /// <summary>
    /// Checks a rules file against the analyzer built from it, in three stages. Each stage
    /// runs only when the one before it passed, since its errors would only repeat them:
    /// <list type="number">
    /// <item>The preludes compile against the examples target.</item>
    /// <item>Each `using` names a namespace (or, for an alias, a namespace or type), and each
    /// name in a filter or rule resolves to one namespace, type or member.</item>
    /// <item>Each example compiles and raises its rule where marked; each counterexample
    /// doesn't. A filter's examples check which declarations it matches. A filter or rule
    /// with a name that didn't resolve, or that uses such a filter, skips this stage.</item>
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
            private readonly ImmutableArray<FilterMatch>.Builder _matches = ImmutableArray.CreateBuilder<FilterMatch>();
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

                return new FileResult(_passed, _failed, _failures.ToImmutable(), _reports.ToImmutable(), _matches.ToImmutable());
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

                // Filters come in dependency order, so each one's filters are checked before it.
                var resolvedFilters = new HashSet<string>();
                foreach (var filter in ruleSet.Filters)
                {
                    if (CheckNames(setup, ruleSet.Examples, filter.Condition, resolvedFilters))
                    {
                        resolvedFilters.Add(filter.Name);
                    }
                }

                var resolvedRules = new HashSet<string>(ruleSet.Rules
                    .Where(r => CheckNames(setup, ruleSet.Examples, Condition(r.Effect), resolvedFilters))
                    .Select(r => r.Id));

                var filters = FilterSource(ruleSet);
                foreach (var item in syntax.Items)
                {
                    switch (item.Value)
                    {
                        case FilterSyntax filter when resolvedFilters.Contains(filter.Name.Value) && filters != null:
                            RunFilterExamples(setup, filter, filters);
                            break;
                        case RuleSyntax rule when resolvedRules.Contains(rule.Id.Value):
                            await RunExamplesAsync(setup, rule);
                            break;
                    }
                }
            }

            /// <summary>
            /// The filters of the analyzer generated from this file, by name; null when it isn't
            /// among the analyzers under test. The analyzer carries its own copy of the engine, so
            /// its filters are reached by reflection, as tests of a symbol.
            /// </summary>
            private Func<string, Compilation, Func<ISymbol, bool>?>? FilterSource(BoundRuleSet ruleSet)
            {
                var analyzer = _runner._analyzers.FirstOrDefault(a => a.GetType().FullName == $"{ruleSet.Namespace}.{ruleSet.ClassName}");
                var method = analyzer?.GetType().GetMethod("GetFilter", new[] { typeof(string), typeof(Compilation) });
                if (method == null)
                {
                    return null;
                }

                return (name, compilation) => (Func<ISymbol, bool>?)method.Invoke(analyzer, new object[] { name, compilation });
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

            /// <returns>
            /// Whether every name in <paramref name="condition"/> resolves to one namespace, type or
            /// member, and every filter it uses is among <paramref name="resolvedFilters"/>. A
            /// filter's own names are reported where the filter is written.
            /// </returns>
            private bool CheckNames(ExampleSetup setup, BoundExamples examples, BoundPredicate condition, HashSet<string> resolvedFilters)
            {
                var ok = FilterReferences(condition).All(resolvedFilters.Contains);
                foreach (var symbol in Symbols(condition))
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
                        Fail(symbol.Span, NameId, $"'{written}' doesn't name a namespace, type or member in {Where(examples)}{imports}");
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

            private void RunFilterExamples(ExampleSetup setup, FilterSyntax filter, Func<string, Compilation, Func<ISymbol, bool>?> filters)
            {
                foreach (var example in filter.Examples)
                {
                    var name = $"{filter.Name.Value} {Describe(example)}";
                    bool? passed = example switch
                    {
                        ViolationExampleSyntax violation => CheckFilter(setup, filter.Name.Value, name, filters, violation.Code, violation.Path?.Value, expectMatch: true, example.Span),
                        CounterexampleSyntax counter => CheckFilter(setup, filter.Name.Value, name, filters, counter.Code, counter.Path?.Value, expectMatch: false, example.Span),
                        FixExampleSyntax => null, // The parser doesn't put these in filters.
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

            /// <summary>
            /// Checks which declarations a filter matches. With [| |] spans, the filter must match
            /// each marked name, and exactly the marked ones of the declarations. Without spans, it
            /// must match at least one declaration; in a counterexample, none.
            /// </summary>
            /// <returns>Whether the example passed.</returns>
            private bool CheckFilter(
                ExampleSetup setup,
                string filterName,
                string name,
                Func<string, Compilation, Func<ISymbol, bool>?> filters,
                Token block,
                string? path,
                bool expectMatch,
                TextSpan exampleSpan)
            {
                if (Compile(setup, name, block, path, expectMatch, exampleSpan) is not { } compiled)
                {
                    return false;
                }

                var (compilation, tree, marked) = compiled;

                var filter = filters(filterName, compilation);
                if (filter == null)
                {
                    // The analyzer was built from another version of this file.
                    return true;
                }

                var model = compilation.GetSemanticModel(tree);
                var declarations = Declarations.In(model).ToList();
                var problems = new List<string>();
                var matched = new HashSet<ISymbol>(Declarations.Comparer);

                void Match(ISymbol symbol, TextSpan span)
                {
                    var location = Location.Create(tree, span);
                    _matches.Add(new FilterMatch(MapToExample(location, tree, marked, block), filterName, Declarations.Describe(symbol)));
                }

                // Each marked name: the filter must match the symbol it declares or refers to.
                var markedSymbols = new HashSet<ISymbol>(Declarations.Comparer);
                foreach (var span in marked.Spans)
                {
                    var symbol = Declarations.At(model, declarations, span);
                    if (symbol == null)
                    {
                        problems.Add($"{Spans(marked.Code, new[] { span })} isn't the name of a declaration or a reference");
                        continue;
                    }

                    markedSymbols.Add(symbol);
                    if (filter(symbol))
                    {
                        Match(symbol, span);
                        matched.Add(symbol);
                    }
                    else
                    {
                        problems.Add($"expected {filterName} to match {Declarations.Describe(symbol)} at {Spans(marked.Code, new[] { span })}, but it doesn't");
                    }
                }

                // Each declaration: what the filter matches, reported once per symbol.
                var unmarkedMatches = new List<Declaration>();
                foreach (var declaration in declarations)
                {
                    if (markedSymbols.Contains(declaration.Symbol) || matched.Contains(declaration.Symbol) || !filter(declaration.Symbol))
                    {
                        continue;
                    }

                    Match(declaration.Symbol, declaration.Name);
                    matched.Add(declaration.Symbol);
                    unmarkedMatches.Add(declaration);
                }

                string Listed(IEnumerable<Declaration> found) =>
                    string.Join(", ", found.Select(d => $"{Declarations.Describe(d.Symbol)} at {Spans(marked.Code, new[] { d.Name })}"));

                if (!expectMatch)
                {
                    if (unmarkedMatches.Count > 0)
                    {
                        problems.Add($"expected {filterName} to match no declaration, but it matches {Listed(unmarkedMatches)}");
                    }
                }
                else if (marked.Spans.IsEmpty)
                {
                    if (unmarkedMatches.Count == 0)
                    {
                        problems.Add($"expected {filterName} to match a declaration, but it matches none");
                    }
                }
                else if (unmarkedMatches.Count > 0)
                {
                    problems.Add($"{filterName} also matches {Listed(unmarkedMatches)}, which {(unmarkedMatches.Count == 1 ? "isn't" : "aren't")} marked");
                }

                if (problems.Count > 0)
                {
                    Fail(exampleSpan, FailureId, $"{name}: {string.Join("; ", problems)}");
                }

                return problems.Count == 0;
            }

            /// <summary>
            /// Compiles an example with the file's preludes, reporting C# errors at their place in
            /// the rules file.
            /// </summary>
            /// <returns>The compilation, the example's tree and its markup; null when it doesn't compile.</returns>
            private (CSharpCompilation Compilation, SyntaxTree Tree, MarkedCode Marked)? Compile(
                ExampleSetup setup,
                string name,
                Token block,
                string? path,
                bool canMark,
                TextSpan exampleSpan)
            {
                var marked = Markup.Parse(block.Value);
                if (!canMark && !marked.Spans.IsEmpty)
                {
                    Fail(exampleSpan, FailureId, $"{name}: a counterexample can't mark spans with [| |]");
                    return null;
                }

                var tree = ExampleSetup.Parse(marked.Code, path ?? "Example.cs");
                var compilation = setup.Compilation.AddSyntaxTrees(tree);
                var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
                foreach (var error in errors)
                {
                    var span = setup.PreludeOf(error.Location.SourceTree) is { } prelude
                        ? MapToPrelude(error.Location, prelude)
                        : MapToExample(error.Location, tree, marked, block);
                    Fail(span, error.Id, $"{name}: {error.GetMessage()}");
                }

                return errors.Count == 0 ? (compilation, tree, marked) : null;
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
                if (Compile(setup, name, block, path, expectViolation, exampleSpan) is not { } compiled)
                {
                    return false;
                }

                var (exampleCompilation, tree, marked) = compiled;

                // Raise the rule whatever its default severity, so hidden and info rules are checked too.
                var compilation = exampleCompilation.WithOptions(exampleCompilation.Options.WithSpecificDiagnosticOptions(
                    new Dictionary<string, ReportDiagnostic> { [id] = ReportDiagnostic.Warn }));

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

        private static BoundPredicate Condition(BoundEffect effect) => effect switch
        {
            BoundForbidUse forbid => forbid.Target,
        };

        /// <summary>The names in a condition, not counting those inside the filters it uses.</summary>
        private static IEnumerable<BoundSymbolPredicate> Symbols(BoundPredicate predicate) => predicate switch
        {
            BoundSymbolPredicate symbol => new[] { symbol },
            BoundOrPredicate or => or.Operands.SelectMany(Symbols),
            BoundAndPredicate and => and.Operands.SelectMany(Symbols),
            BoundNotPredicate not => Symbols(not.Operand),
            BoundKeywordPredicate => Enumerable.Empty<BoundSymbolPredicate>(),
            BoundFilterPredicate => Enumerable.Empty<BoundSymbolPredicate>(),
            BoundRelationPredicate relation => Symbols(relation.Operand),
            BoundInPredicate @in => Symbols(@in.Operand),
        };

        /// <summary>The filters a condition uses directly.</summary>
        private static IEnumerable<string> FilterReferences(BoundPredicate predicate) => predicate switch
        {
            BoundFilterPredicate filter => new[] { filter.Name },
            BoundOrPredicate or => or.Operands.SelectMany(FilterReferences),
            BoundAndPredicate and => and.Operands.SelectMany(FilterReferences),
            BoundNotPredicate not => FilterReferences(not.Operand),
            BoundRelationPredicate relation => FilterReferences(relation.Operand),
            BoundInPredicate @in => FilterReferences(@in.Operand),
            BoundSymbolPredicate or BoundKeywordPredicate => Enumerable.Empty<string>(),
        };

        private static bool IsNamespace(Compilation compilation, string name) => SymbolResolver.Namespace(compilation, name) != null;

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
