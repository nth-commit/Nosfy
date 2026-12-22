using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Host;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler;
using Nosfy.Compiler.Binding;
using Nosfy.Compiler.Generation;
using Nosfy.Compiler.Language;
using Nosfy.Engine;
using Token = Nosfy.Compiler.Language.NosfyLexer.Token;

namespace Nosfy.ExampleRunner
{
    /// <summary>A problem the runner found, placed in the rules file.</summary>
    /// <param name="Id">
    /// NOSFY010 for a failed example, NOSFY011 for a name that doesn't resolve, NOSFY012 or a NuGet
    /// error ID for a package that doesn't restore, or a C# compiler error ID.
    /// </param>
    /// <param name="IsWarning">Whether the problem is a warning, which doesn't fail the run: NOSFY014.</param>
    public sealed record RunnerDiagnostic(string Path, TextSpan Span, LinePosition Start, string Id, string Message, bool IsWarning = false)
    {
        /// <summary>MSBuild's canonical error format, so a build shows it at its place in the rules file.</summary>
        public override string ToString() => $"{Path}({Start.Line + 1},{Start.Character + 1}): {(IsWarning ? "warning" : "error")} {Id}: {Message}";
    }

    /// <summary>A diagnostic a rule's analyzer reported in one of its examples, placed in the rules file.</summary>
    public sealed record ExampleReport(TextSpan Span, string Id, DiagnosticSeverity Severity, string Message);

    /// <summary>A symbol a selector matched in one of its examples, placed in the rules file.</summary>
    /// <param name="Symbol">The symbol's kind and name, e.g. "class Contoso.Orders.OrdersController".</param>
    public sealed record SelectorMatch(TextSpan Span, string Selector, string Symbol);

    /// <summary>A fix that a fix's example applied, at the diagnostic it applied to, placed in the rules file.</summary>
    /// <param name="Title">The code action's title, as the IDE shows it.</param>
    public sealed record ExampleFix(TextSpan Span, string Id, string Title);

    /// <param name="Passed">Examples and nonexamples that passed.</param>
    /// <param name="Failed">Examples and nonexamples that ran and failed, by compile error or by the check.</param>
    /// <param name="Failures">Every problem found, in the examples or before them.</param>
    /// <param name="Reports">Everything the analyzers reported in rule examples, passing or not.</param>
    /// <param name="Matches">Everything the selectors matched in selector examples, passing or not.</param>
    /// <param name="Fixes">The fixes that fixes' examples applied to their first block's diagnostics.</param>
    public sealed record FileResult(
        int Passed,
        int Failed,
        ImmutableArray<RunnerDiagnostic> Failures,
        ImmutableArray<ExampleReport> Reports,
        ImmutableArray<SelectorMatch> Matches,
        ImmutableArray<ExampleFix> Fixes);

    /// <summary>
    /// Checks a rules file against the analyzer built from it, in three stages. Each stage
    /// runs only when the one before it passed, since its errors would only repeat them:
    /// <list type="number">
    /// <item>The packages restore for the target, and the preludes compile against both.</item>
    /// <item>Each name in a selector or rule resolves to one namespace, type or member.</item>
    /// <item>Each example compiles and raises its rule where marked; each nonexample
    /// doesn't. A selector's examples check which declarations it matches. A selector or rule
    /// with a name that didn't resolve, or that uses such a selector, skips this stage.</item>
    /// </list>
    /// A file with compile errors (NOSFY001-NOSFY003) is left to the rules compiler, which reports them.
    /// </summary>
    public sealed class ExampleRunner
    {
        private const string FailureId = "NOSFY010";
        private const string NameId = "NOSFY011";
        private const string GenericSiblingId = "NOSFY014";

        /// <summary>Roslyn's ID for an exception an analyzer throws.</summary>
        private const string AnalyzerExceptionId = "AD0001";

        private readonly ImmutableArray<DiagnosticAnalyzer> _analyzers;
        private readonly string? _rootNamespace;
        private readonly PackageRestore _packages;
        private readonly HostServices _workspaceHost;

        /// <param name="rootNamespace">The rules project's RootNamespace, which a file without a `namespace` line takes.</param>
        /// <param name="packages">Restores the files' `package` items; by default into <see cref="PackageRestore.DefaultCacheDirectory"/>.</param>
        /// <param name="workspaceHost">The services of the workspace a fix runs in; by default Roslyn's own.</param>
        public ExampleRunner(ImmutableArray<DiagnosticAnalyzer> analyzers, string? rootNamespace = null, PackageRestore? packages = null, HostServices? workspaceHost = null)
        {
            _analyzers = analyzers;
            _rootNamespace = rootNamespace;
            _packages = packages ?? new PackageRestore(PackageRestore.DefaultCacheDirectory);
            _workspaceHost = workspaceHost ?? MefHostServices.DefaultHost;
        }

        public async Task<FileResult> RunFileAsync(string path, string text) => (await RunFilesAsync(new[] { (path, text) }))[0];

        /// <summary>
        /// Checks several rules files, in order. Every file's packages start restoring before the
        /// first file runs, so a file's restore overlaps the files before it, and restores of
        /// different packages overlap each other.
        /// </summary>
        public async Task<ImmutableArray<FileResult>> RunFilesAsync(IReadOnlyList<(string Path, string Text)> files)
        {
            var compiled = files
                .Select(f => (f.Path, Source: SourceText.From(f.Text), Compiled: NosfyGenerator.Compile(f.Path, f.Text, rootNamespace: _rootNamespace)))
                .ToList();
            var restores = compiled
                .Select(f => f.Compiled.RuleSet is { } ruleSet ? _packages.ResolveAsync(ruleSet.Examples.Target, ruleSet.Examples.Packages) : null)
                .ToList();

            var results = ImmutableArray.CreateBuilder<FileResult>(files.Count);
            for (var i = 0; i < compiled.Count; i++)
            {
                var (path, source, result) = compiled[i];
                results.Add(await new FileRun(this, path, source).RunAsync(result, restores[i]));
            }

            return results.MoveToImmutable();
        }

        /// <summary>
        /// Checks a rules file's code without its analyzer, for an editor: the packages restore,
        /// the preludes compile, the names resolve, and each example's blocks compile. These are
        /// the problems the first two stages and the compiles of the third find, at the same places
        /// and under the same IDs. Nothing runs an analyzer, so no example passes or fails its
        /// check. A file with compile errors gives none, as in a full run.
        /// </summary>
        public async Task<ImmutableArray<RunnerDiagnostic>> CompileFileAsync(string path, string text, CancellationToken cancellationToken = default)
        {
            var compiled = NosfyGenerator.Compile(path, text, rootNamespace: _rootNamespace);
            if (compiled.RuleSet is not { } ruleSet)
            {
                return ImmutableArray<RunnerDiagnostic>.Empty;
            }

            // Other calls may share the restore, so a cancelled call stops waiting and leaves it running.
            var packages = await _packages.ResolveAsync(ruleSet.Examples.Target, ruleSet.Examples.Packages).WaitAsync(cancellationToken);
            var run = new FileRun(this, path, SourceText.From(text), compileOnly: true, cancellationToken);
            return (await run.RunAsync(compiled, Task.FromResult(packages))).Failures;
        }

        /// <summary>The state of one file's run.</summary>
        private sealed class FileRun
        {
            private readonly ExampleRunner _runner;
            private readonly string _path;
            private readonly SourceText _source;
            private readonly ImmutableArray<RunnerDiagnostic>.Builder _failures = ImmutableArray.CreateBuilder<RunnerDiagnostic>();
            private readonly ImmutableArray<ExampleReport>.Builder _reports = ImmutableArray.CreateBuilder<ExampleReport>();
            private readonly ImmutableArray<ExampleFix>.Builder _fixes = ImmutableArray.CreateBuilder<ExampleFix>();
            private readonly ImmutableArray<SelectorMatch>.Builder _matches = ImmutableArray.CreateBuilder<SelectorMatch>();
            private readonly bool _compileOnly;
            private readonly CancellationToken _cancellationToken;
            private int _passed;
            private int _failed;
            private BoundRuleSet? _ruleSet;

            /// <summary>The provided types the rules test, which every example needs; see <see cref="ProvidedStubs.RuleTypes"/>.</summary>
            private ImmutableArray<ProvidedStubs.RuleType> _ruleTypes = ImmutableArray<ProvidedStubs.RuleType>.Empty;

            /// <param name="compileOnly">Compiles each example's blocks and stops there; see <see cref="CompileFileAsync"/>.</param>
            public FileRun(ExampleRunner runner, string path, SourceText source, bool compileOnly = false, CancellationToken cancellationToken = default)
            {
                _runner = runner;
                _path = path;
                _source = source;
                _compileOnly = compileOnly;
                _cancellationToken = cancellationToken;
            }

            /// <param name="restore">The file's package restore, started with every other file's; null for a file with compile errors.</param>
            public async Task<FileResult> RunAsync(CompileResult compiled, Task<PackageResolution>? restore)
            {
                if (compiled.RuleSet is { } ruleSet && restore != null)
                {
                    await RunAsync(compiled.Syntax, ruleSet, await restore);
                }

                return new FileResult(_passed, _failed, _failures.ToImmutable(), _reports.ToImmutable(), _matches.ToImmutable(), _fixes.ToImmutable());
            }

            private async Task RunAsync(NosfyGrammar.FileSyntax syntax, BoundRuleSet ruleSet, PackageResolution packages)
            {
                _ruleSet = ruleSet;
                _ruleTypes = ProvidedStubs.RuleTypes(ruleSet);
                foreach (var error in packages.Errors)
                {
                    Fail(PackageSpan(ruleSet.Examples.Packages, error), error.Id, error.Message);
                }

                if (!packages.Errors.IsEmpty)
                {
                    return;
                }

                var setup = ExampleSetup.Create(ruleSet.Examples.Target, ruleSet.Examples.Preludes, packages.Paths, ruleSet.Examples.Frameworks.Select(f => f.Name));
                foreach (var (prelude, error) in setup.Errors)
                {
                    var name = prelude.AssemblyName is { } assembly ? $"prelude \"{assembly}\"" : "prelude";
                    Fail(MapToPrelude(error.Location, prelude), error.Id, $"{name}: {error.GetMessage()}");
                }

                if (!setup.Errors.IsEmpty)
                {
                    return;
                }

                // Selectors and typesets come in dependency order, so each one's selectors and typesets are checked before it.
                var resolvedSelectors = new HashSet<string>();
                var declared = syntax.Items.Select(i => i.Choice?.Value switch
                    {
                        NosfyGrammar.SelectorSyntax selector => selector.Identifier,
                        NosfyGrammar.TypesetSyntax typeset => typeset.Identifier,
                        _ => null,
                    })
                    .OfType<NosfyGrammar.IdentifierToken>()
                    .GroupBy(identifier => identifier.Text)
                    .ToDictionary(g => g.Key, g => g.First().Span);
                foreach (var selector in ruleSet.Selectors)
                {
                    // A selector's or typeset's name reads as a name, so it mustn't be one: 'Infrastructure' would mean two things.
                    if (declared.TryGetValue(selector.Name, out var nameSpan) && SymbolResolver.Resolve(setup.Compilation, selector.Name).FirstOrDefault() is { } same)
                    {
                        var what = same is INamespaceSymbol ? "namespace" : same is ITypeSymbol ? "type" : "member";
                        var item = selector.Typeset ? "typeset" : "selector";
                        Fail(new TextSpan(nameSpan.Start, nameSpan.Length), NameId, $"{char.ToUpperInvariant(item[0])}{item.Substring(1)} '{selector.Name}' has the name of the {what} {same.ToDisplayString()} in {Where(ruleSet.Examples)}, so '{selector.Name}' would mean two things; give the {item} another name");
                        continue;
                    }

                    if (CheckNames(setup, ruleSet, selector.Condition, resolvedSelectors))
                    {
                        resolvedSelectors.Add(selector.Name);
                    }
                }

                var ruleSyntax = syntax.Items
                    .Select(i => i.Choice?.Value)
                    .OfType<NosfyGrammar.RuleSyntax>()
                    .Where(r => r.Identifier != null)
                    .GroupBy(r => r.Identifier!.Text)
                    .ToDictionary(g => g.Key, g => g.First());
                var resolvedRules = new HashSet<string>(ruleSet.Rules
                    .Where(r => CheckNames(setup, ruleSet, new BoundAndPredicate(r.Cases.Select(c => BoundNames.Condition(c.Effect)).ToImmutableArray()), resolvedSelectors)
                        & r.Cases.All(c => CheckProperty(setup, ruleSet, c.Effect, ruleSyntax.TryGetValue(r.Id, out var rule) ? rule : null)))
                    .Select(r => r.Id));

                if (_compileOnly)
                {
                    CompileExamples(setup, syntax, resolvedSelectors, resolvedRules);
                    return;
                }

                var selectors = SelectorSource(ruleSet);
                foreach (var item in syntax.Items)
                {
                    switch (item.Choice?.Value)
                    {
                        case NosfyGrammar.SelectorSyntax selector when resolvedSelectors.Contains(selector.Identifier!.Text) && selectors != null:
                            RunSelectorExamples(setup, selector.Identifier.Text, selector.Examples, selectors, typesOnly: false);
                            break;
                        case NosfyGrammar.TypesetSyntax typeset when typeset.Identifier is { } identifier && resolvedSelectors.Contains(identifier.Text) && selectors != null:
                            RunSelectorExamples(setup, identifier.Text, typeset.Examples, selectors, typesOnly: true);
                            break;
                        case NosfyGrammar.RuleSyntax rule when resolvedRules.Contains(rule.Identifier!.Text):
                            await RunExamplesAsync(setup, rule);
                            break;
                    }
                }
            }

            /// <summary>
            /// The selectors of the analyzer generated from this file, by name; null when it isn't
            /// among the analyzers under test. The analyzer carries its own copy of the engine, so
            /// its selectors are reached by reflection, as tests of a symbol.
            /// </summary>
            private Func<string, Compilation, Func<ISymbol, bool>?>? SelectorSource(BoundRuleSet ruleSet)
            {
                var analyzer = _runner._analyzers.FirstOrDefault(a => a.GetType().FullName == $"{ruleSet.Namespace}.{ruleSet.ClassName}");
                var method = analyzer?.GetType().GetMethod("GetSelector", new[] { typeof(string), typeof(Compilation) });
                if (method == null)
                {
                    return null;
                }

                return (name, compilation) => (Func<ISymbol, bool>?)method.Invoke(analyzer, new object[] { name, compilation });
            }

            /// <returns>
            /// Whether every name in <paramref name="condition"/> resolves to one namespace, type or
            /// member, or is one that an `assembly` provides, and every selector it uses is among
            /// <paramref name="resolvedSelectors"/>. A selector's own names are reported where the
            /// selector is written.
            /// </returns>
            /// <summary>
            /// The property a `forbid multiple` groups by with `by P` must be a property of some type
            /// in the examples' references or preludes, a property the rule's examples declare, or
            /// a member a `provides` line names. With `by P.Q`, Q must be a settable property of the
            /// type of such a P; a P only examples or a `provides` line declare leaves Q to the examples.
            /// </summary>
            private bool CheckProperty(ExampleSetup setup, BoundRuleSet ruleSet, BoundEffect effect, NosfyGrammar.RuleSyntax? rule)
            {
                if (effect is not BoundForbidMultiple { Property: { } path } multiple)
                {
                    return true;
                }

                var names = path.Split('.');
                var found = new List<IPropertySymbol>();
                var pending = new Stack<INamespaceOrTypeSymbol>();
                pending.Push(setup.Compilation.GlobalNamespace);
                while (pending.Count > 0)
                {
                    foreach (var member in pending.Pop().GetMembers())
                    {
                        if (member is INamespaceOrTypeSymbol container)
                        {
                            pending.Push(container);
                        }

                        if (member is IPropertySymbol { IsIndexer: false } property && (property.Name == names[0] || property.Name.EndsWith("." + names[0], StringComparison.Ordinal)))
                        {
                            found.Add(property);
                        }
                    }
                }

                if (found.Count == 0)
                {
                    // The counted declarations may be the examples' own, or types an `assembly` provides.
                    var examples = rule == null
                        ? Enumerable.Empty<string>()
                        : Bodies(rule).SelectMany(b => b.Body.Examples).Select(e => e.CodeBlock?.Token.Text).OfType<string>();
                    if (examples.Any(code => ExampleSetup.Parse(Markup.Parse(code).Code, "Example.cs").GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax>().Any(p => p.Identifier.Text == names[0]))
                        || ruleSet.Assemblies.SelectMany(a => a.Provides).Any(p => !p.Below && p.Name.EndsWith("." + names[0], StringComparison.Ordinal)))
                    {
                        return true;
                    }

                    Fail(new TextSpan(multiple.PropertySpan.Start, names[0].Length), NameId, $"No type in {Where(ruleSet.Examples)}, and no declaration in the rule's examples, has a property named '{names[0]}'; 'by' takes the name of a property the counted declarations have");
                    return false;
                }

                if (names.Length < 2)
                {
                    return true;
                }

                static IEnumerable<ITypeSymbol> WithBases(ITypeSymbol type)
                {
                    for (var current = type; current != null; current = current.BaseType)
                    {
                        yield return current;
                    }
                }

                if (found.Any(p => WithBases(p.Type).Any(t => t.GetMembers(names[1]).OfType<IPropertySymbol>().Any(q => !q.IsIndexer && q.SetMethod != null))))
                {
                    return true;
                }

                var types = string.Join(", ", found.Select(p => p.Type.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)).Distinct().OrderBy(t => t, StringComparer.Ordinal));
                Fail(new TextSpan(multiple.PropertySpan.End - names[1].Length, names[1].Length), NameId, $"'{names[0]}' is a {types}, which has no settable property named '{names[1]}'; 'by {names[0]}.Q' takes a property its initializer sets");
                return false;
            }

            private bool CheckNames(ExampleSetup setup, BoundRuleSet ruleSet, BoundPredicate condition, HashSet<string> resolvedSelectors)
            {
                var ok = SelectorReferences(condition).All(resolvedSelectors.Contains);
                var unresolved = new HashSet<TextSpan>();

                // A glob that matches nothing in the examples may match the analyzed code.
                foreach (var name in BoundNames.In(condition).Where(name => name.Kind != BoundNameKind.Glob))
                {
                    var candidates = name.Kind == BoundNameKind.Attribute
                        ? SymbolResolver.ResolveAttribute(setup.Compilation, name.Reference).Select(t => t.ToDisplayString()).ToList()
                        : Candidates(setup.Compilation, name);

                    // The analyzer checks a provided name in its own assembly, so the examples needn't have it.
                    if (candidates.Count == 1)
                    {
                        // A method's name alone holds for every arity of it, so '<..>' after it says nothing.
                        var written = _source.ToString(name.Span);
                        if (name.Reference.EndsWith("`*", StringComparison.Ordinal) && written.Replace(" ", "").EndsWith("<..>", StringComparison.Ordinal)
                            && SymbolResolver.Resolve(setup.Compilation, name.Reference).FirstOrDefault() is IMethodSymbol)
                        {
                            var bare = written.Substring(0, written.LastIndexOf('<')).TrimEnd();
                            Fail(name.Span, NameId, $"'{written}' holds for every arity of the method, as '{bare}' alone does; leave out '<..>'");
                            ok = false;
                            continue;
                        }

                        CheckGenericSiblings(setup.Compilation, name, condition);
                        continue;
                    }

                    if (candidates.Count == 0 && (name.Kind == BoundNameKind.Attribute ? BoundAssembly.ProvidingAttribute(ruleSet.Assemblies, name.Reference) : BoundAssembly.Providing(ruleSet.Assemblies, name.Reference)) != null)
                    {
                        continue;
                    }

                    ok = false;
                    unresolved.Add(name.Span);
                    if (candidates.Count > 1)
                    {
                        // As in C#, [X] is ambiguous when both X and XAttribute are attributes; only the suffix tells them apart.
                        var advice = name.Kind == BoundNameKind.Attribute && candidates.Any(c => c.EndsWith("Attribute"))
                            ? "write the full name, with the 'Attribute' suffix for the type that has it"
                            : "write the full name";
                        Fail(name.Span, NameId, $"'{_source.ToString(name.Span)}' is ambiguous between {string.Join(" and ", candidates)}; {advice}");
                    }
                    else
                    {
                        var what = name.Kind switch
                        {
                            BoundNameKind.Attribute => "an attribute type",
                            BoundNameKind.Type => "a type",
                            _ => "a namespace, type or member",
                        };
                        // A plain name is the type without type arguments, so a name only generic types have names nothing.
                        var generic = name.Kind != BoundNameKind.Attribute && !name.Reference.Contains('`')
                            ? SymbolResolver.Resolve(setup.Compilation, name.Reference + "`*").OfType<INamedTypeSymbol>().OrderBy(t => t.Arity).FirstOrDefault()
                            : null;
                        var written = _source.ToString(name.Span);
                        Fail(name.Span, NameId, generic != null
                            ? $"{Written(name)} names only generic types, as {generic.ToDisplayString()}, and a name without type arguments is a type without them; write '{written}<{string.Join(", ", generic.TypeParameters.Select(_ => "_"))}>' for that arity, or '{written}<..>' for every arity"
                            : $"{Written(name)} doesn't name {what} in {Where(ruleSet.Examples)}");
                    }
                }

                // A name that resolves needs an overload its lists match; one that doesn't is reported above, or by the analyzer.
                foreach (var overload in BoundNames.WithParameters(condition))
                {
                    var compilation = setup.Compilation;
                    var reference = overload.Name.Reference;
                    var resolved = SymbolResolver.Resolve(compilation, reference);
                    // An entry whose name doesn't resolve is reported above.
                    var entries = overload.Lists.SelectMany(list => list.Pattern).Where(t => t != null).SelectMany(t => t!.Arguments);
                    if (resolved.IsEmpty || entries.Any(entry => unresolved.Contains(entry.Span)) || Overloads.CanMatch(compilation, reference, overload.Encoded))
                    {
                        continue;
                    }

                    ok = false;
                    var written = overload.Written(_source);
                    var described = Overloads.Described(compilation, reference).ToList();
                    Fail(overload.Name.Span, NameId, described.Count == 0
                        ? $"'{written}' has a parameter list, and {resolved[0].ToDisplayString()} has none; a list goes with a method or indexer, and a constructor is tested by its kind, as in 'forbid reference constructor' with 'where declared_in={resolved[0].ToDisplayString()} parameters=(int)'"
                        : $"'{written}' matches no overload of {SymbolResolver.Display(BoundNames.Definition(reference))} in {Where(ruleSet.Examples)}; its overloads take {Listed(described)}");
                }

                return ok;
            }

            /// <summary>The overloads a message lists, up to five.</summary>
            private static string Listed(List<string> overloads) =>
                overloads.Count <= 5
                    ? string.Join(", ", overloads)
                    : $"{string.Join(", ", overloads.Take(5))} and {overloads.Count - 5} more";

            /// <summary>
            /// NOSFY014: a type name without type arguments is that type alone, so `return=
            /// System.Threading.Tasks.Task` misses `Task&lt;int&gt;`. The warning goes on a name of a
            /// non-generic type that has generic types of the same name beside it, unless the
            /// condition also names them, as `Task&lt;..&gt;` does, or takes the name with `any()` and
            /// they derive from it.
            /// </summary>
            private void CheckGenericSiblings(Compilation compilation, BoundName name, BoundPredicate condition)
            {
                if (name.Kind == BoundNameKind.Attribute || name.Reference.Contains('[') || name.Reference.Contains('`')
                    || SymbolResolver.Resolve(compilation, name.Reference).FirstOrDefault() is not INamedTypeSymbol { Arity: 0 } type)
                {
                    return;
                }

                // Naming one of them, or taking the name with `any` when they derive from it, shows the author knows.
                var siblings = (type.ContainingType?.GetTypeMembers(type.Name) ?? type.ContainingNamespace.GetTypeMembers(type.Name))
                    .Where(sibling => sibling.Arity > 0)
                    .OrderBy(sibling => sibling.Arity)
                    .ToList();
                // A parameter list holds exact types, so neither 'any' nor 'X<_>' could go there.
                if (BoundNames.InParameters(condition).Any(n => n.Span == name.Span))
                {
                    return;
                }

                // 'base(X)' holds for a type deriving from X<T> when X<T> derives from X, as 'any(X)' does.
                var named = BoundNames.In(condition).Select(n => n.Reference).ToHashSet();
                var withAny = BoundNames.WithAny(condition).Concat(BoundNames.UnderBase(condition)).Any(n => n.Span == name.Span);
                if (siblings.Count == 0 || named.Contains($"{name.Reference}`*") || siblings.Any(sibling => named.Contains($"{name.Reference}`{sibling.Arity}"))
                    || (withAny && siblings.All(sibling => DerivesFrom(sibling, type))))
                {
                    return;
                }

                var written = _source.ToString(name.Span);
                var first = siblings[0];
                var others = siblings.Count == 1 ? "" : $" or the {siblings.Count - 1} other generic types of its name";
                Warn(name.Span, GenericSiblingId, $"'{written}' is {type.ToDisplayString()} alone, not {first.ToDisplayString()}{others}; write '{written}<..>' for every arity"
                    + (siblings.All(sibling => DerivesFrom(sibling, type)) ? $", or 'any({written})' to take the types derived from it as well" : ""));
            }

            private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol @base)
            {
                for (var current = type.BaseType; current != null; current = current.BaseType)
                {
                    if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, @base))
                    {
                        return true;
                    }
                }

                return type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, @base));
            }

            /// <summary>A name as written, and in full when it starts with an alias, where a mistake may be in the alias.</summary>
            private string Written(BoundName name)
            {
                var written = _source.ToString(name.Span);
                var full = SymbolResolver.Display(name.Reference);
                return string.Concat(written.Where(c => c != '@' && !char.IsWhiteSpace(c))) == full ? $"'{written}'" : $"'{written}' ({full})";
            }

            /// <summary>What a name resolves to: one entry, since a member's overloads share a name. A name that must be a type counts only types.</summary>
            private static List<string> Candidates(Compilation compilation, BoundName name) =>
                SymbolResolver.Resolve(compilation, name.Reference)
                    .Where(symbol => name.Kind != BoundNameKind.Type || symbol is ITypeSymbol)
                    .Take(1)
                    .Select(symbol => symbol.ToDisplayString())
                    .ToList();

            /// <summary>
            /// Runs a rule's examples. The file has no syntax errors, so the rule's lines stand in
            /// the grammar's order and its view holds them all.
            /// </summary>
            private async Task RunExamplesAsync(ExampleSetup setup, NosfyGrammar.RuleSyntax rule)
            {
                var id = rule.Identifier!.Text;
                var analyzers = _runner._analyzers
                    .Where(a => a.SupportedDiagnostics.Any(d => d.Id == id))
                    .ToImmutableArray();
                if (analyzers.IsEmpty)
                {
                    // Not part of the analyzer under test.
                    return;
                }

                // A case's examples check what that case reports: an earlier case may report the same code.
                foreach (var (caseNumber, body) in Bodies(rule))
                {
                    var checkedId = caseNumber is { } n ? $"{id} case {n}" : id;
                    // The body's examples, with whether each passed, for a fix's `example N`.
                    var violations = new List<(NosfyGrammar.ExampleSyntax Example, bool? Passed)>();
                    foreach (var example in body.Examples)
                    {
                        var name = $"{checkedId} {Describe(example)}";
                        var violation = example.Kind == NosfyGrammar.ExampleKind.Example;
                        var passed = await CheckAsync(setup, id, caseNumber, name, analyzers, example.CodeBlock!.Token, Path(example), expectViolation: violation, example.Node.Span);
                        if (violation)
                        {
                            violations.Add((example, passed));
                        }

                        Count(passed);
                    }

                    var fixes = body.Fixes;
                    for (var i = 0; i < fixes.Count; i++)
                    {
                        // A fix is named by its place when there is more than one.
                        var fixName = fixes.Count > 1 ? $"fix {i + 1}" : "fix";
                        foreach (var example in fixes[i].FixBody?.FixExamples ?? Array.Empty<NosfyGrammar.FixExampleSyntax>())
                        {
                            if (example.Integer is { } reference)
                            {
                                // The binder checked the number. The example was checked as an
                                // example already; when it failed, its failure stands for both.
                                var (referenced, passed) = violations[int.Parse(reference.Text) - 1];
                                var label = referenced.String is { } l ? $" (\"{l.Text}\")" : "";
                                var name = $"{checkedId} {fixName} example {reference.Text}{label}";
                                Count(passed == true
                                    ? await CheckFixAsync(setup, id, caseNumber, i + 1, name, analyzers, example, referenced.CodeBlock!.Token, Path(referenced), checkBefore: false)
                                    : null);
                            }
                            else
                            {
                                var name = $"{checkedId} {fixName} {Describe(example.String?.Token)}";
                                Count(await CheckFixAsync(setup, id, caseNumber, i + 1, name, analyzers, example, example.Before!.Value, example.Path?.Text, checkBefore: true));
                            }
                        }
                    }
                }
            }

            /// <summary>A rule's body, or each case's, with the case's number to name it in failures.</summary>
            private static (int? Case, NosfyGrammar.RuleBodySyntax Body)[] Bodies(NosfyGrammar.RuleSyntax rule) =>
                rule.RuleBody is { } ruleBody
                    ? new[] { (Case: (int?)null, Body: ruleBody) }
                    : rule.RuleCases
                        .Select((c, i) => (Case: (int?)(i + 1), Body: c.RuleBody!))
                        .ToArray();

            /// <summary>
            /// Compiles every code block of the examples of the selectors and rules whose names
            /// resolved, as a full run would before its checks: an example's block, a fix example's
            /// first block, and each `becomes` block, which may leave a rule's TODO markers.
            /// </summary>
            private void CompileExamples(ExampleSetup setup, NosfyGrammar.FileSyntax syntax, HashSet<string> selectors, HashSet<string> rules)
            {
                foreach (var item in syntax.Items)
                {
                    switch (item.Choice?.Value)
                    {
                        case NosfyGrammar.SelectorSyntax selector when selectors.Contains(selector.Identifier!.Text):
                            CompileExamples(setup, selector.Identifier.Text, selector.Examples);
                            break;
                        case NosfyGrammar.TypesetSyntax typeset when typeset.Identifier is { } identifier && selectors.Contains(identifier.Text):
                            CompileExamples(setup, identifier.Text, typeset.Examples);
                            break;
                        case NosfyGrammar.RuleSyntax rule when rules.Contains(rule.Identifier!.Text):
                            CompileExamples(setup, rule);
                            break;
                    }
                }
            }

            private void CompileExamples(ExampleSetup setup, NosfyGrammar.RuleSyntax rule)
            {
                var id = rule.Identifier!.Text;
                foreach (var (caseNumber, body) in Bodies(rule))
                {
                    var checkedId = caseNumber is { } n ? $"{id} case {n}" : id;
                    foreach (var example in body.Examples)
                    {
                        _cancellationToken.ThrowIfCancellationRequested();
                        var violation = example.Kind == NosfyGrammar.ExampleKind.Example;
                        Compile(setup, $"{checkedId} {Describe(example)}", example.CodeBlock!.Token, Path(example), violation, example.Node.Span);
                    }

                    var violations = body.Examples.Where(e => e.Kind == NosfyGrammar.ExampleKind.Example).ToList();
                    var fixes = body.Fixes;
                    for (var i = 0; i < fixes.Count; i++)
                    {
                        var fixName = fixes.Count > 1 ? $"fix {i + 1}" : "fix";
                        foreach (var example in fixes[i].FixBody?.FixExamples ?? Array.Empty<NosfyGrammar.FixExampleSyntax>())
                        {
                            _cancellationToken.ThrowIfCancellationRequested();
                            string name;
                            string? path;
                            if (example.Integer is { } reference)
                            {
                                // The referenced example compiled with the body's examples.
                                var referenced = violations[int.Parse(reference.Text) - 1];
                                var label = referenced.String is { } l ? $" (\"{l.Text}\")" : "";
                                name = $"{checkedId} {fixName} example {reference.Text}{label}";
                                path = Path(referenced);
                            }
                            else
                            {
                                name = $"{checkedId} {fixName} {Describe(example.String?.Token)}";
                                path = example.Path?.Text;
                                if (Compile(setup, name, example.Before!.Value, path, canMark: true, example.Node.Span) == null)
                                {
                                    continue;
                                }
                            }

                            Compile(setup, $"{name}, its 'becomes' block", example.After!.Value, example.AfterPath?.Text ?? path, canMark: false, example.Node.Span, todoRule: id);
                        }
                    }
                }
            }

            private void Count(bool? passed)
            {
                if (passed == true)
                {
                    _passed++;
                }
                else if (passed == false)
                {
                    _failed++;
                }
            }

            /// <summary>Compiles the examples of a selector or a typeset.</summary>
            private void CompileExamples(ExampleSetup setup, string id, IReadOnlyList<NosfyGrammar.ExampleSyntax> examples)
            {
                foreach (var example in examples)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    Compile(setup, $"{id} {Describe(example)}", example.CodeBlock!.Token, Path(example), example.Kind == NosfyGrammar.ExampleKind.Example, example.Node.Span);
                }
            }

            /// <param name="typesOnly">Whether only type declarations count, as for a typeset.</param>
            private void RunSelectorExamples(ExampleSetup setup, string id, IReadOnlyList<NosfyGrammar.ExampleSyntax> examples, Func<string, Compilation, Func<ISymbol, bool>?> selectors, bool typesOnly)
            {
                foreach (var example in examples)
                {
                    var name = $"{id} {Describe(example)}";
                    Count(CheckSelector(setup, id, name, selectors, example.CodeBlock!.Token, Path(example), expectMatch: example.Kind == NosfyGrammar.ExampleKind.Example, example.Node.Span, typesOnly));
                }
            }

            /// <summary>
            /// Checks which declarations a selector or a typeset matches. With [| |] spans, it must
            /// match each marked name, and exactly the marked ones of the declarations. Without
            /// spans, it must match at least one declaration; in a nonexample, none. For a typeset,
            /// only type declarations count, and a marked name must be a type's.
            /// </summary>
            /// <returns>Whether the example passed.</returns>
            private bool CheckSelector(
                ExampleSetup setup,
                string selectorName,
                string name,
                Func<string, Compilation, Func<ISymbol, bool>?> selectors,
                Token block,
                string? path,
                bool expectMatch,
                TextSpan exampleSpan,
                bool typesOnly = false)
            {
                if (Compile(setup, name, block, path, expectMatch, exampleSpan) is not { } compiled)
                {
                    return false;
                }

                var (compilation, tree, marked) = compiled;

                var selector = selectors(selectorName, compilation);
                if (selector == null)
                {
                    // The analyzer was built from another version of this file.
                    return true;
                }

                var model = compilation.GetSemanticModel(tree);
                var declarations = Declarations.In(model).Where(d => !typesOnly || IsType(d.Symbol)).ToList();
                var problems = new List<string>();

                // The first place in the code a problem is about, where the failure is reported.
                TextSpan? place = null;
                void Problem(string problem, TextSpan at)
                {
                    problems.Add(problem);
                    place ??= at;
                }

                var matched = new HashSet<ISymbol>(Declarations.Comparer);

                void Match(ISymbol symbol, TextSpan span)
                {
                    var location = Location.Create(tree, span);
                    _matches.Add(new SelectorMatch(MapToExample(location, tree, marked, block), selectorName, Declarations.Describe(symbol)));
                }

                // Each marked name: the selector must match the symbol it declares or refers to.
                var markedSymbols = new HashSet<ISymbol>(Declarations.Comparer);
                foreach (var span in marked.Spans)
                {
                    var symbol = Declarations.At(model, declarations, span);
                    if (symbol == null)
                    {
                        Problem($"{Spans(marked.Code, new[] { span })} isn't the name of a declaration or a reference", span);
                        continue;
                    }

                    if (typesOnly && !IsType(symbol))
                    {
                        Problem($"A typeset holds types; mark only type declarations, and {Declarations.Describe(symbol)} at {Spans(marked.Code, new[] { span })} isn't one", span);
                        continue;
                    }

                    markedSymbols.Add(symbol);
                    if (selector(symbol))
                    {
                        Match(symbol, span);
                        matched.Add(symbol);
                    }
                    else
                    {
                        Problem($"expected {selectorName} to match {Declarations.Describe(symbol)} at {Spans(marked.Code, new[] { span })}, but it doesn't", span);
                    }
                }

                // Each declaration: what the selector matches, reported once per symbol.
                var unmarkedMatches = new List<Declaration>();
                foreach (var declaration in declarations)
                {
                    if (markedSymbols.Contains(declaration.Symbol) || matched.Contains(declaration.Symbol) || !selector(declaration.Symbol))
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
                        Problem($"expected {selectorName} to match no declaration, but it matches {Listed(unmarkedMatches)}", unmarkedMatches[0].Name);
                    }
                }
                else if (marked.Spans.IsEmpty)
                {
                    if (unmarkedMatches.Count == 0)
                    {
                        problems.Add($"expected {selectorName} to match a declaration, but it matches none");
                    }
                }
                else if (unmarkedMatches.Count > 0)
                {
                    Problem($"{selectorName} also matches {Listed(unmarkedMatches)}, which {(unmarkedMatches.Count == 1 ? "isn't" : "aren't")} marked", unmarkedMatches[0].Name);
                }

                if (problems.Count > 0)
                {
                    var at = place is { } span ? MapToExample(Location.Create(tree, span), tree, marked, block) : exampleSpan;
                    Fail(at, FailureId, $"{name}: {string.Join("; ", problems)}");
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
                TextSpan exampleSpan,
                string? todoRule = null)
            {
                var marked = Markup.Parse(block.Text);
                if (!canMark && !marked.Spans.IsEmpty)
                {
                    Fail(exampleSpan, FailureId, $"{name}: a nonexample can't mark spans with [| |]");
                    return null;
                }

                var tree = ExampleSetup.Parse(marked.Code, path ?? "Example.cs");
                var compilation = setup.Compilation.AddSyntaxTrees(tree);
                var allowed = todoRule == null ? null : TodoErrors(tree, todoRule);
                List<Diagnostic> Errors(CSharpCompilation c) => c.GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Where(d => allowed == null || d.Location.SourceTree != tree || !allowed(d))
                    .ToList();
                var errors = Errors(compilation);

                // Names an `assembly` provides get stubs, found in one walk, as do the provided types the rules test; one more compilation checks the example with them.
                if ((errors.Count > 0 || !_ruleTypes.IsEmpty) && StubsFor(compilation, tree) is { IsEmpty: false } stubs)
                {
                    compilation = setup.Compilation.AddReferences(stubs).AddSyntaxTrees(tree);
                    errors = Errors(compilation);
                }
                foreach (var error in errors)
                {
                    var span = setup.PreludeOf(error.Location.SourceTree) is { } prelude
                        ? MapToPrelude(error.Location, prelude)
                        : MapToExample(error.Location, tree, marked, block);
                    Fail(span, error.Id, $"{name}: {error.GetMessage()}");
                }

                return errors.Count == 0 ? (compilation, tree, marked) : null;
            }

            /// <summary>
            /// Stub assemblies for the provided names an example uses and its compilation doesn't
            /// declare. An assembly that a named prelude declares gets none: the prelude is its source.
            /// </summary>
            private ImmutableArray<MetadataReference> StubsFor(CSharpCompilation compilation, SyntaxTree tree) =>
                _ruleSet is { Assemblies.IsEmpty: false } ruleSet
                    ? ProvidedStubs.For(
                        compilation,
                        tree,
                        ruleSet.Assemblies,
                        ruleSet.Examples.Preludes.Select(p => p.AssemblyName).OfType<string>(),
                        ruleSet.Provided,
                        _ruleTypes,
                        out _)
                    : ImmutableArray<MetadataReference>.Empty;

            /// <summary>
            /// The stubs a fix's workspace references: one set for its first block and its `becomes`
            /// block, since the fix may write names, as a template's, that only the second uses.
            /// </summary>
            private ImmutableArray<MetadataReference> StubsFor(ExampleSetup setup, params (string Code, string Path)[] blocks)
            {
                if (_ruleSet is not { Assemblies.IsEmpty: false } ruleSet)
                {
                    return ImmutableArray<MetadataReference>.Empty;
                }

                // A block that compiles needs no stubs of its own, but the rules' types may still be missing.
                var compiled = blocks
                    .Select(block => ExampleSetup.Parse(block.Code, block.Path))
                    .Select(tree => (Compilation: setup.Compilation.AddSyntaxTrees(tree), Tree: tree))
                    .ToList();
                var failing = compiled
                    .Where(block => block.Compilation.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
                    .ToList();
                if (failing.Count == 0 && !_ruleTypes.IsEmpty)
                {
                    failing.Add(compiled[0]);
                }

                return ProvidedStubs.For(failing, ruleSet.Assemblies, ruleSet.Examples.Preludes.Select(p => p.AssemblyName).OfType<string>(), ruleSet.Provided, _ruleTypes, out _);
            }

            /// <summary>
            /// The errors that the code a fix left to a person causes, at the rule's TODO markers in a
            /// `becomes` block: errors in the code after a marker, as `$todo("note", code)` writes
            /// it, and a call's complaints about its arguments when a marker is among them. Any
            /// other error, such as a misspelled name in the template, still fails the example.
            /// </summary>
            private static Func<Diagnostic, bool> TodoErrors(SyntaxTree tree, string ruleId)
            {
                var code = new List<TextSpan>();
                var calls = new List<TextSpan>();
                foreach (var marker in tree.GetRoot().DescendantTrivia()
                    .Where(t => t.IsKind(SyntaxKind.MultiLineCommentTrivia) && t.ToString().Contains($"TODO({ruleId}):")))
                {
                    // A comment after a token on its line trails that token; the marker is for the code after it.
                    var next = marker.Token.TrailingTrivia.Contains(marker) ? marker.Token.GetNextToken() : marker.Token;
                    var written = next.Parent?.AncestorsAndSelf()
                        .TakeWhile(n => n.SpanStart == next.SpanStart && n is Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax)
                        .LastOrDefault();
                    if (written != null)
                    {
                        code.Add(written.Span);
                    }

                    if (next.Parent?.AncestorsAndSelf().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.BaseArgumentListSyntax>().FirstOrDefault() is { Parent: { } call } list
                        && list.FullSpan.Contains(marker.Span))
                    {
                        calls.Add(call.Span);
                    }
                }

                return error =>
                    code.Any(span => span.Contains(error.Location.SourceSpan))
                    || (ArgumentErrors.Contains(error.Id) && calls.Any(span => span.Contains(error.Location.SourceSpan)));
            }

            /// <summary>
            /// A call's complaints about its arguments: none given for a required parameter, no
            /// overload or constructor that takes that many, an argument of the wrong type, type
            /// arguments it can't infer.
            /// </summary>
            private static readonly HashSet<string> ArgumentErrors = new HashSet<string> { "CS7036", "CS1501", "CS1503", "CS1729", "CS0411" };

            /// <returns>Whether the example passed.</returns>
            /// <param name="caseNumber">For a case's example, the case, whose diagnostics alone are checked.</param>
            private async Task<bool> CheckAsync(
                ExampleSetup setup,
                string id,
                int? caseNumber,
                string name,
                ImmutableArray<DiagnosticAnalyzer> analyzers,
                Token block,
                string? path,
                bool expectViolation,
                TextSpan exampleSpan,
                bool allowTodoErrors = false)
            {
                if (Compile(setup, name, block, path, expectViolation, exampleSpan, allowTodoErrors ? id : null) is not { } compiled)
                {
                    return false;
                }

                var (exampleCompilation, tree, marked) = compiled;

                // Raise the rule whatever its default severity, so hidden and info rules are checked too.
                var compilation = exampleCompilation.WithOptions(exampleCompilation.Options.WithSpecificDiagnosticOptions(
                    new Dictionary<string, ReportDiagnostic> { [id] = ReportDiagnostic.Warn }));

                // A prelude may raise the rule too; only the example's own code is checked. In a
                // 'becomes' block, the markers the fix left report too, and are expected.
                var diagnostics = await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync();

                // An exception in the analyzer, such as one a `custom` method throws, stops its
                // check of that code, so the example can't tell what the rule reports.
                if (diagnostics.FirstOrDefault(d => d.Id == AnalyzerExceptionId) is { } exception)
                {
                    var message = exception.GetMessage();
                    var firstLine = message.Split('\n')[0].TrimEnd('\r');
                    Fail(exampleSpan, FailureId, $"{name}: {firstLine}");
                    return false;
                }

                var reported = diagnostics
                    .Where(d => d.Id == id && d.Location.SourceTree == tree)
                    .Where(d => !(allowTodoErrors && DiagnosticArguments.IsMarker(d)))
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

                // A rule that needs every source type reports at the compilation's end in build mode,
                // and at once in live mode; both must report the same.
                if (analyzers.Any(a => a.SupportedDiagnostics.Any(d => d.Id == id && d.CustomTags.Contains(WellKnownDiagnosticTags.CompilationEnd))))
                {
                    var live = (await compilation.WithAnalyzers(analyzers, new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, LiveOptions.Instance)).GetAnalyzerDiagnosticsAsync())
                        .Where(d => d.Id == id && d.Location.SourceTree == tree)
                        .Where(d => !(allowTodoErrors && DiagnosticArguments.IsMarker(d)))
                        .ToList();
                    static string Shown(IEnumerable<Diagnostic> found) =>
                        string.Join("; ", found.Select(d => $"{d.Location.SourceSpan.Start}: {d.GetMessage()}").OrderBy(text => text, StringComparer.Ordinal));
                    if (Shown(live) != Shown(reported))
                    {
                        Fail(exampleSpan, FailureId, $"{name}: live mode reports {live.Count} where build mode reports {reported.Count}, so the two modes disagree");
                        return false;
                    }
                }

                var checkedReports = caseNumber is { } number
                    ? reported.Where(d => d.Descriptor.CustomTags.Contains(CaseTags.For(number))).ToList()
                    : reported;
                var failure = Judge(caseNumber is { } n ? $"{id} case {n}" : id, marked, checkedReports, expectViolation);
                if (failure != null && expectViolation && caseNumber is { } current)
                {
                    failure += Shadowed(current, marked, checkedReports, reported);
                }
                if (failure != null)
                {
                    // At the code the failure is about, so an editor marks that line; at the
                    // example's line when there is none, as when nothing was reported.
                    var place = FailurePlace(marked, checkedReports, expectViolation) is { } span
                        ? MapToExample(Location.Create(tree, span), tree, marked, block)
                        : exampleSpan;
                    Fail(place, FailureId, $"{name}: {failure}");
                }

                return failure == null;
            }

            /// <summary>
            /// Where in the example's code a failed check is: the first marked span the rule missed,
            /// or else the first report the example doesn't expect. Null when the failure has no
            /// place in the code, as when an unmarked example raised nothing.
            /// </summary>
            private static TextSpan? FailurePlace(MarkedCode marked, List<Diagnostic> reported, bool expectViolation)
            {
                var actual = reported.Select(d => d.Location.SourceSpan).Distinct().ToList();
                if (!expectViolation || marked.Spans.IsEmpty)
                {
                    return actual.Count > 0 && !expectViolation ? actual[0] : null;
                }

                var missed = marked.Spans.Except(actual).ToList();
                if (missed.Count > 0)
                {
                    return missed[0];
                }

                var unexpected = actual.Except(marked.Spans).ToList();
                return unexpected.Count > 0 ? unexpected[0] : null;
            }

            /// <summary>
            /// A fix's `example … becomes …`. The first block raises the rule at its spans, as an
            /// example does. The fix, applied to each of those diagnostics in turn, turns the first
            /// block into the second. The second block compiles and doesn't raise the rule.
            /// </summary>
            /// <param name="before">The first block: the example's own, or the one `example N` refers to.</param>
            /// <param name="checkBefore">False when the first block was already checked as an example.</param>
            /// <returns>Whether the example passed.</returns>
            private async Task<bool> CheckFixAsync(
                ExampleSetup setup,
                string id,
                int? caseNumber,
                int fixNumber,
                string name,
                ImmutableArray<DiagnosticAnalyzer> analyzers,
                NosfyGrammar.FixExampleSyntax example,
                Token before,
                string? path,
                bool checkBefore)
            {
                if (checkBefore && !await CheckAsync(setup, id, caseNumber, name, analyzers, before, path, expectViolation: true, example.Node.Span))
                {
                    return false;
                }

                if (FixProvider(analyzers) is not { } provider)
                {
                    Fail(example.Node.Span, FailureId, $"{name}: the analyzer has no code fix provider");
                    return false;
                }

                var marked = Markup.Parse(before.Text);
                var stubs = StubsFor(setup, (marked.Code, path ?? "Example.cs"), (example.After!.Value.Text, example.AfterPath?.Text ?? path ?? "Example.cs"));
                var (result, resultPath, offered, error) = await ApplyFixAsync(_runner._workspaceHost, setup, stubs, id, caseNumber, fixNumber, analyzers, provider, marked.Code, path ?? "Example.cs");
                var tree = ExampleSetup.Parse(marked.Code, path ?? "Example.cs");
                foreach (var (span, title) in offered)
                {
                    _fixes.Add(new ExampleFix(MapToExample(Location.Create(tree, span), tree, marked, before), id, title));
                }

                if (error != null)
                {
                    Fail(example.Node.Span, FailureId, $"{name}: {error}");
                    return false;
                }

                if (Difference(example.After!.Value.Text, result!) is { } difference)
                {
                    Fail(example.Node.Span, FailureId, $"{name}: the fixed code differs from the 'becomes' block at line {difference.Line}: expected {difference.Expected}, but the fix wrote {difference.Actual}");
                    return false;
                }

                var expectedPath = example.AfterPath?.Text ?? path ?? "Example.cs";
                if (resultPath != expectedPath)
                {
                    Fail(example.Node.Span, FailureId, example.AfterPath == null
                        ? $"{name}: the fix renamed the document to \"{resultPath}\"; say so with 'becomes file=\"{resultPath}\"'"
                        : $"{name}: the 'becomes' block is in \"{expectedPath}\", but the fix left the document in \"{resultPath}\"");
                    return false;
                }

                return await CheckAsync(setup, id, caseNumber, $"{name}, its 'becomes' block", analyzers, example.After!.Value, example.AfterPath?.Text ?? path, expectViolation: false, example.Node.Span, allowTodoErrors: true);
            }

            /// <summary>The code fix provider generated in the rule's analyzer class.</summary>
            private static CodeFixProvider? FixProvider(ImmutableArray<DiagnosticAnalyzer> analyzers) =>
                analyzers
                    .Select(a => a.GetType().GetNestedType(Emitter.FixesClass))
                    .Where(t => t != null && typeof(CodeFixProvider).IsAssignableFrom(t))
                    .Select(t => (CodeFixProvider)Activator.CreateInstance(t!)!)
                    .FirstOrDefault();

            /// <summary>
            /// Applies a fix to the rule's diagnostics in <paramref name="code"/>, one at a time,
            /// working out the diagnostics again after each change. It stops when none is left, or
            /// after as many changes as there were diagnostics at the start.
            /// </summary>
            /// <param name="fixNumber">The fix to apply: its place among the case's fixes, from 1.</param>
            /// <returns>
            /// The fixed code and the document's path, which a fix may rename; or why the fix
            /// couldn't be applied; and the fix's title at each diagnostic in the unchanged code.
            /// </returns>
            private static async Task<(string? Code, string? Path, List<(TextSpan Span, string Title)> Offered, string? Error)> ApplyFixAsync(
                HostServices host,
                ExampleSetup setup,
                ImmutableArray<MetadataReference> stubs,
                string id,
                int? caseNumber,
                int fixNumber,
                ImmutableArray<DiagnosticAnalyzer> analyzers,
                CodeFixProvider provider,
                string code,
                string path)
            {
                using var workspace = new AdhocWorkspace(host);
                var compilation = setup.Compilation;
                var project = workspace.AddProject(ProjectInfo.Create(
                    ProjectId.CreateNewId(),
                    VersionStamp.Default,
                    "Example",
                    "Example",
                    LanguageNames.CSharp,
                    compilationOptions: compilation.Options.WithSpecificDiagnosticOptions(
                        new Dictionary<string, ReportDiagnostic> { [id] = ReportDiagnostic.Warn }),
                    parseOptions: ExampleSetup.ParseOptions,
                    metadataReferences: compilation.References.Concat(stubs)));
                foreach (var tree in compilation.SyntaxTrees)
                {
                    project = project.AddDocument(tree.FilePath, await tree.GetTextAsync()).Project;
                }

                var added = project.AddDocument(path, code);
                var documentId = added.Id;
                var solution = added.Project.Solution;
                var key = RuleFix.KeyFor(id, caseNumber ?? 1, fixNumber);
                async Task<CodeAction?> FixFor(Document document, Diagnostic diagnostic)
                {
                    var actions = new List<CodeAction>();
                    await provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None));
                    return actions.FirstOrDefault(a => a.EquivalenceKey == key);
                }

                var offered = new List<(TextSpan Span, string Title)>();
                var limit = int.MaxValue;
                for (var changes = 0; changes < limit; changes++)
                {
                    var document = solution.GetDocument(documentId)!;
                    var diagnostics = await DiagnosticsAsync(document, id, caseNumber, analyzers);
                    if (limit == int.MaxValue)
                    {
                        limit = diagnostics.Count;
                        foreach (var diagnostic in diagnostics)
                        {
                            if (await FixFor(document, diagnostic) is { } offer)
                            {
                                offered.Add((diagnostic.Location.SourceSpan, offer.Title));
                            }
                        }
                    }

                    if (diagnostics.Count == 0)
                    {
                        break;
                    }

                    if (await FixFor(document, diagnostics[0]) is not { } fix)
                    {
                        return (null, null, offered, $"the fix wasn't offered for {Format(diagnostics[0])}");
                    }

                    var change = (await fix.GetOperationsAsync(CancellationToken.None)).OfType<ApplyChangesOperation>().FirstOrDefault();
                    if (change == null)
                    {
                        return (null, null, offered, $"the fix changed nothing at {Format(diagnostics[0])}");
                    }

                    solution = change.ChangedSolution;
                }

                var fixedDocument = solution.GetDocument(documentId)!;
                return ((await fixedDocument.GetTextAsync()).ToString(), fixedDocument.Name, offered, null);
            }

            /// <summary>The rule's diagnostics in one document, or for a case, that case's.</summary>
            private static async Task<List<Diagnostic>> DiagnosticsAsync(Document document, string id, int? caseNumber, ImmutableArray<DiagnosticAnalyzer> analyzers)
            {
                var compilation = (await document.Project.GetCompilationAsync())!;
                var tree = await document.GetSyntaxTreeAsync();
                return (await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync())
                    .Where(d => d.Id == id && d.Location.SourceTree == tree)
                    .Where(d => caseNumber is not { } number || d.Descriptor.CustomTags.Contains(CaseTags.For(number)))
                    .OrderBy(d => d.Location.SourceSpan.Start)
                    .ToList();
            }

            /// <summary>
            /// The first line where the fixed code differs from the expected, both quoted; null when
            /// they match. Line endings and trailing blank lines don't count.
            /// </summary>
            private static (int Line, string Expected, string Actual)? Difference(string expected, string actual)
            {
                static string[] Lines(string code) => code.Replace("\r\n", "\n").TrimEnd().Split('\n');

                var expectedLines = Lines(expected);
                var actualLines = Lines(actual);
                for (var i = 0; i < Math.Max(expectedLines.Length, actualLines.Length); i++)
                {
                    var e = Quote(expectedLines, i);
                    var a = Quote(actualLines, i);
                    if (e != a)
                    {
                        return (i + 1, e, a);
                    }
                }

                return null;
            }

            private static string Quote(string[] lines, int index) =>
                index >= lines.Length ? "the end of the code"
                : lines[index].Trim().Length == 0 ? "a blank line"
                : $"'{lines[index]}'";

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

                var expected = $"expected {id} at {Spans(marked.Code, marked.Spans)}";
                return actual.Count == 0
                    ? $"{expected}, but it wasn't reported"
                    : $"{expected}, but it was reported at {Spans(marked.Code, actual)}";
            }

            /// <summary>
            /// For a case's example that missed marked spans, the earlier cases that reported at those
            /// spans. The first case that matches an occurrence reports it, so the later case never does.
            /// </summary>
            private static string Shadowed(int caseNumber, MarkedCode marked, List<Diagnostic> checkedReports, List<Diagnostic> reported)
            {
                var missed = marked.Spans.Except(checkedReports.Select(d => d.Location.SourceSpan)).ToImmutableHashSet();
                var earlier = reported
                    .Select(d => (Case: CaseTags.Of(d.Descriptor.CustomTags), Span: d.Location.SourceSpan))
                    .Where(r => r.Case < caseNumber && missed.Contains(r.Span))
                    .GroupBy(r => r.Case!.Value)
                    .OrderBy(g => g.Key)
                    .ToList();
                if (earlier.Count == 0)
                {
                    return "";
                }

                var parts = earlier.Select(g => $"Case {g.Key} reported {Spans(marked.Code, g.Select(r => r.Span).Distinct().OrderBy(s => s.Start))} first");
                var cases = string.Join(" and ", earlier.Select(g => $"case {g.Key}"));
                var above = earlier.Count == 1 ? $"case {earlier[0].Key}" : "them";
                return $". {string.Join(". ", parts)}. An occurrence goes to the first case that matches it. Move case {caseNumber} above {above}, or narrow {cases}.";
            }

            /// <summary>The `package` line an error names, or the first one when it names none.</summary>
            private static TextSpan PackageSpan(ImmutableArray<BoundPackage> packages, PackageError error) =>
                packages
                    .Where(p => System.Text.RegularExpressions.Regex.IsMatch(error.Message, $@"(?<![\w.-]){System.Text.RegularExpressions.Regex.Escape(p.Id)}(?![\w-]|\.\w)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    .DefaultIfEmpty(packages[0])
                    .First()
                    .Span;

            /// <summary>Whether a symbol is a type a typeset can hold: a type declared by name, not a type parameter.</summary>
            private static bool IsType(ISymbol symbol) => symbol is ITypeSymbol and not ITypeParameterSymbol;

            /// <summary>
            /// Reports a failure once: a typeset's names, which a type argument holds in its place,
            /// are checked with the typeset and with each rule that uses it.
            /// </summary>
            private void Fail(TextSpan span, string id, string message) =>
                Add(new RunnerDiagnostic(_path, span, _source.Lines.GetLinePosition(span.Start), id, message));

            private void Warn(TextSpan span, string id, string message) =>
                Add(new RunnerDiagnostic(_path, span, _source.Lines.GetLinePosition(span.Start), id, message, IsWarning: true));

            private void Add(RunnerDiagnostic failure)
            {
                if (!_failures.Contains(failure))
                {
                    _failures.Add(failure);
                }
            }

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
                var lines = SourceText.From(block.Text).Lines.GetLinePositionSpan(inMarked);
                return CodeBlocks.ToFile(_source, block.Span, lines);
            }

            private static string Where(BoundExamples examples) =>
                (examples.Packages.IsEmpty ? $"the examples' references ({References(examples)})" : $"the examples' references ({References(examples)}) or packages")
                + (examples.Preludes.IsEmpty ? "" : " or preludes");

            /// <summary>The target, then each framework: "net8.0, Microsoft.AspNetCore.App".</summary>
            private static string References(BoundExamples examples) =>
                string.Join(", ", examples.Frameworks.Select(f => f.Name).Prepend(examples.Target));
        }

        /// <summary>The selectors and typesets a condition uses directly, a scan's marker in a type argument or a parameter list included.</summary>
        private static IEnumerable<string> SelectorReferences(BoundPredicate predicate) => predicate switch
        {
            BoundSelectorPredicate selector => new[] { selector.Name },
            BoundSymbolPredicate symbol => Markers(symbol.Reference),
            BoundParametersPredicate parameters => parameters.Pattern.OfType<BoundTypeName>().SelectMany(type => Markers(type.Reference)),
            BoundOrPredicate or => or.Operands.SelectMany(SelectorReferences),
            BoundAndPredicate and => and.Operands.SelectMany(SelectorReferences),
            BoundNotPredicate not => SelectorReferences(not.Operand),
            BoundRelationPredicate relation => SelectorReferences(relation.Operand),
            BoundViaPredicate via => SelectorReferences(via.Method),
            BoundScanPredicate scan => scan.Lines.SelectMany(line => SelectorReferences(line.Declaration)),
            BoundInPredicate @in => SelectorReferences(@in.Operand),
            BoundDeclaredInPredicate declaredIn => SelectorReferences(declaredIn.Operand),
            BoundAttributePredicate attribute => SelectorReferences(attribute.Type),
            BoundKeywordPredicate or BoundGlobPredicate or BoundAttributeTypePredicate or BoundCustomPredicate or BoundModifierPredicate or BoundNamePredicate or BoundFilePredicate or BoundExpressionPredicate => Enumerable.Empty<string>(),
        };

        /// <summary>The scans a reference's type arguments name by their marker, as "@Entity".</summary>
        private static IEnumerable<string> Markers(string reference) =>
            System.Text.RegularExpressions.Regex.Matches(reference, "@([A-Za-z_][A-Za-z0-9_]*)").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value);

        /// <summary>An example as failures name it: <c>example "label"</c>, or <c>nonexample</c>.</summary>
        private static string Describe(NosfyGrammar.ExampleSyntax example)
        {
            var keyword = example.Kind == NosfyGrammar.ExampleKind.Nonexample ? "nonexample" : "example";
            return example.String is { } label ? $"{keyword} \"{label.Text}\"" : keyword;
        }

        /// <summary>The example's document path, from <c>file="path"</c>.</summary>
        private static string? Path(NosfyGrammar.ExampleSyntax example) => example.FileName?.String?.Text;

        private static string Describe(Token? label) => label is { } l ? $"example \"{l.Text}\"" : "example";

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

    /// <summary>The global options of a project that sets NosfyLiveAnalysis, so cross-type rules report in live mode.</summary>
    internal sealed class LiveOptions : AnalyzerConfigOptionsProvider
    {
        public static readonly LiveOptions Instance = new LiveOptions();

        private static readonly Options Global = new Options(new Dictionary<string, string> { ["build_property.NosfyLiveAnalysis"] = "true" });

        private static readonly Options Empty = new Options(new Dictionary<string, string>());

        public override AnalyzerConfigOptions GlobalOptions => Global;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Empty;

        private sealed class Options : AnalyzerConfigOptions
        {
            private readonly Dictionary<string, string> _values;

            public Options(Dictionary<string, string> values) => _values = values;

            public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) => _values.TryGetValue(key, out value);
        }
    }
}
