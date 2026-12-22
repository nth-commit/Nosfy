using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nosfy.Engine
{
    public abstract partial class RuleSetAnalyzer
    {
        /// <summary>
        /// Registers the counterpart rules. A `forbid` reports a counterpart from its own symbol
        /// action. A `require` needs every source type: in build mode, the symbol actions fill each
        /// case's table and a compilation end action reports; in live mode, each declaration asks a
        /// table built the first time one does, and reports at once.
        /// </summary>
        private static void RegisterCounterparts(CompilationStartAnalysisContext context, CounterpartRule[] rules, bool live)
        {
            context.RegisterSymbolAction(c => AnalyzeCounterparts(c, rules, live), SymbolKind.NamedType);
            if (!live && rules.Any(rule => rule.Cases.Any(c => c.Require)))
            {
                context.RegisterCompilationEndAction(c => ReportRequired(c, rules));
            }
        }

        /// <summary>
        /// Checks a type written in source against each counterpart case. As a counterpart, a
        /// `forbid` reports it for each declaration `of` matches that it belongs to, at the
        /// base-list entry that brings C in. As a declaration `of` matches, a `require` reports it
        /// without a counterpart, at its identifier: in live mode here, in build mode at the end.
        /// Of a rule's cases, the first that reports does.
        /// </summary>
        private static void AnalyzeCounterparts(SymbolAnalysisContext context, CounterpartRule[] rules, bool live)
        {
            var symbol = (INamedTypeSymbol)context.Symbol;
            if (!IsWrittenDeclaration(symbol) || symbol.Locations.IsEmpty)
            {
                return;
            }

            var place = Place.Of(symbol.Locations[0].SourceTree);
            foreach (var rule in rules)
            {
                if (!live && rule.Collects)
                {
                    // The `of` tests run here, in parallel, so the end only looks up what matched.
                    List<CounterpartCase>? owned = null;
                    foreach (var @case in rule.Cases)
                    {
                        if (!@case.Require)
                        {
                            continue;
                        }

                        @case.Table.Add(symbol);
                        if (@case.Owner(symbol, symbol, null, place))
                        {
                            (owned ??= new List<CounterpartCase>()).Add(@case);
                        }
                    }

                    if (owned != null)
                    {
                        rule.Owners.Add((symbol, owned));
                    }
                }

                foreach (var @case in rule.Cases)
                {
                    if (@case.Require
                        ? live && Required(context.ReportDiagnostic, symbol, place, @case, @case.LiveTable)
                        : Forbidden(context, symbol, place, @case))
                    {
                        break;
                    }
                }
            }
        }

        /// <summary>Build mode: reports each declaration a `require` case's `of` matches that no source type is a counterpart of.</summary>
        private static void ReportRequired(CompilationAnalysisContext context, CounterpartRule[] rules)
        {
            foreach (var rule in rules.Where(r => r.Collects))
            {
                var reported = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                foreach (var (symbol, owned) in rule.Owners)
                {
                    if (!reported.Add(symbol))
                    {
                        continue;
                    }

                    foreach (var @case in owned)
                    {
                        if (!@case.Table.Has(symbol))
                        {
                            Report(context.ReportDiagnostic, symbol, @case);
                            break;
                        }
                    }
                }
            }
        }

        /// <summary>A `require counterpart`: reports a declaration `of` matches that has no counterpart.</summary>
        private static bool Required(Action<Diagnostic> report, INamedTypeSymbol symbol, Place? place, CounterpartCase @case, CounterpartTable table)
        {
            if (!@case.Owner(symbol, symbol, null, place) || table.Has(symbol))
            {
                return false;
            }

            Report(report, symbol, @case);
            return true;
        }

        private static void Report(Action<Diagnostic> report, INamedTypeSymbol symbol, CounterpartCase @case)
        {
            var display = Display(symbol);
            report(DiagnosticArguments.Create(
                @case.Descriptor,
                symbol.Locations[0],
                @case.Number,
                display,
                "",
                DescribeSite(symbol),
                @case.Expected,
                DiagnosticArguments.NameOf(symbol),
                new[] { display }));
        }

        /// <summary>A `forbid counterpart`: reports a counterpart once for each declaration `of` matches that it belongs to.</summary>
        private static bool Forbidden(SymbolAnalysisContext context, INamedTypeSymbol symbol, Place? place, CounterpartCase @case)
        {
            if (symbol.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Interface) || !@case.Counterpart(symbol, symbol, null, place))
            {
                return false;
            }

            var reported = false;
            foreach (var (owner, through) in @case.OwnersOf(symbol))
            {
                if (!@case.Owner(owner, owner, null, Place.Of(owner.Locations.FirstOrDefault(l => l.IsInSource)?.SourceTree)))
                {
                    continue;
                }

                var (location, entry) = EntryBringing(symbol, through, context.Compilation, context.CancellationToken);
                var shown = Display(through);
                if (entry != null && !SymbolEqualityComparer.Default.Equals(entry, through))
                {
                    shown += ", through " + Display(entry);
                }

                context.ReportDiagnostic(DiagnosticArguments.Create(
                    @case.Descriptor,
                    location ?? symbol.Locations[0],
                    @case.Number,
                    Display(symbol),
                    shown,
                    DescribeSite(symbol),
                    name: DiagnosticArguments.NameOf(symbol),
                    variables: new[] { Display(owner) }));
                reported = true;
            }

            return reported;
        }

        private static string Display(ISymbol symbol) => Shown.Name(symbol);

        private sealed class CounterpartRule
        {
            public CounterpartRule(RuleDefinition rule, CounterpartCase[] cases)
            {
                Rule = rule;
                Cases = cases;
                Collects = cases.Any(c => c.Require);
            }

            public RuleDefinition Rule { get; }

            public CounterpartCase[] Cases { get; }

            /// <summary>Whether a case is a `require`, whose declarations build mode checks at the end.</summary>
            public bool Collects { get; }

            /// <summary>Build mode: each source type a `require` case's `of` matches, with those cases in order.</summary>
            public System.Collections.Concurrent.ConcurrentBag<(INamedTypeSymbol Symbol, List<CounterpartCase> Cases)> Owners { get; } =
                new System.Collections.Concurrent.ConcurrentBag<(INamedTypeSymbol, List<CounterpartCase>)>();
        }

        /// <summary>
        /// A counterpart case bound to a compilation. For a `require`, a table records each
        /// declaration a source type is a counterpart of: build mode fills it from the symbol
        /// actions, and live mode from one walk of the source types, the first time a declaration
        /// asks. A referenced assembly can't use the compilation's types, so it holds no counterpart
        /// of a declaration a `require` checks.
        /// </summary>
        private sealed class CounterpartCase
        {
            private readonly string _variable;
            private readonly ImmutableArray<INamedTypeSymbol> _targets;
            private readonly TypeArguments _arguments;
            private readonly Lazy<CounterpartTable>? _live;

            private CounterpartCase(int number, DiagnosticDescriptor descriptor, Counterpart effect, SymbolTest counterpart, SymbolTest owner, ImmutableArray<INamedTypeSymbol> targets, TypeArguments arguments, Compilation compilation)
            {
                Number = number;
                Descriptor = descriptor;
                Require = effect.Require;
                Expected = Shown.Written(effect.Expected, compilation);
                Counterpart = counterpart;
                Owner = owner;
                _variable = effect.Variable;
                _targets = targets;
                _arguments = arguments;
                Table = new CounterpartTable(this);
                if (Require)
                {
                    _live = new Lazy<CounterpartTable>(() => CounterpartTable.Walk(this, compilation.Assembly), LazyThreadSafetyMode.ExecutionAndPublication);
                }
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public bool Require { get; }

            public string Expected { get; }

            /// <summary>Tests a counterpart: the unindented `where` lines.</summary>
            public SymbolTest Counterpart { get; }

            /// <summary>Tests the declaration a counterpart belongs to: the `where` lines under `of`.</summary>
            public SymbolTest Owner { get; }

            /// <summary>Build mode: the table the symbol actions fill.</summary>
            public CounterpartTable Table { get; }

            /// <summary>Live mode: the table one walk of the source types fills.</summary>
            public CounterpartTable LiveTable => _live!.Value;

            /// <returns>Null when C names no type the compilation has, so nothing can be a counterpart.</returns>
            /// <param name="descriptor">The descriptor the case reports with, for the mode it runs in.</param>
            public static CounterpartCase? Create(int number, DiagnosticDescriptor descriptor, Counterpart effect, SymbolPredicate.Binding binding)
            {
                var definition = TypeArguments.Split(effect.Reference, out var references);
                var targets = binding.Resolve(definition).OfType<INamedTypeSymbol>().ToImmutableArray();
                if (targets.IsEmpty || !TypeArguments.TryResolve(binding, references, out var arguments) || arguments == null)
                {
                    return null;
                }

                return new CounterpartCase(number, descriptor, effect, effect.Declaration.Bind(binding), effect.Owner.Bind(binding), targets, arguments, binding.Compilation);
            }

            /// <summary>
            /// The types a counterpart belongs to, each with the construction of C that binds it,
            /// the first among the counterpart's base types; not the counterpart itself.
            /// </summary>
            public List<(ITypeSymbol Owner, ITypeSymbol Through)> OwnersOf(INamedTypeSymbol type)
            {
                var found = new List<(ITypeSymbol, ITypeSymbol)>();
                foreach (var construction in SymbolPredicate.BasesOf(type))
                {
                    if (construction is not INamedTypeSymbol named || !IsTarget(named))
                    {
                        continue;
                    }

                    foreach (var values in _arguments.Bindings(named.TypeArguments, new TypeValues(new[] { _variable })))
                    {
                        if (values.Get(_variable) is { } owner && Bindable(owner)
                            && !SymbolEqualityComparer.Default.Equals(owner.OriginalDefinition, type.OriginalDefinition)
                            && !found.Any(f => SymbolEqualityComparer.Default.Equals(f.Item1, owner)))
                        {
                            found.Add((owner, named));
                        }
                    }
                }

                return found;
            }

            private bool IsTarget(INamedTypeSymbol type)
            {
                foreach (var target in _targets)
                {
                    if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, target))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>
        /// The declarations source types are counterparts of, for one `require` case. Both modes
        /// fill it the same way, a type at a time.
        /// </summary>
        private sealed class CounterpartTable
        {
            private readonly CounterpartCase _case;
            private readonly System.Collections.Concurrent.ConcurrentDictionary<ISymbol, byte> _owners =
                new System.Collections.Concurrent.ConcurrentDictionary<ISymbol, byte>(SymbolEqualityComparer.Default);

            public CounterpartTable(CounterpartCase @case) => _case = @case;

            /// <summary>Live mode: a table of every type of the compilation's source, nested ones included.</summary>
            public static CounterpartTable Walk(CounterpartCase @case, IAssemblySymbol assembly)
            {
                var table = new CounterpartTable(@case);
                foreach (var type in SourceTypes(assembly))
                {
                    table.Add(type);
                }

                return table;
            }

            /// <summary>Records the declarations <paramref name="type"/> is a counterpart of, when it is one.</summary>
            public void Add(INamedTypeSymbol type)
            {
                if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Interface))
                {
                    return;
                }

                var owners = _case.OwnersOf(type);
                if (owners.Count == 0 || !_case.Counterpart(type, type, null, Place.Of(type.Locations.FirstOrDefault(l => l.IsInSource)?.SourceTree)))
                {
                    return;
                }

                foreach (var (owner, _) in owners)
                {
                    _owners.TryAdd(owner.OriginalDefinition, 0);
                }
            }

            /// <summary>Whether a source type is a counterpart of <paramref name="declaration"/>.</summary>
            public bool Has(INamedTypeSymbol declaration) => _owners.ContainsKey(declaration.OriginalDefinition);
        }

        /// <summary>A type the variable may stand for: a type parameter, or a type the compilation can't resolve, has no counterparts.</summary>
        private static bool Bindable(ITypeSymbol type) => type.TypeKind is not (TypeKind.TypeParameter or TypeKind.Error);

        /// <summary>The types of an assembly's source, nested ones included, as the analyzer driver visits them.</summary>
        private static IEnumerable<INamedTypeSymbol> SourceTypes(IAssemblySymbol assembly)
        {
            var pending = new Stack<INamespaceOrTypeSymbol>();
            pending.Push(assembly.GlobalNamespace);
            while (pending.Count > 0)
            {
                var container = pending.Pop();
                foreach (var member in container.GetMembers())
                {
                    if (member is INamespaceSymbol ns)
                    {
                        pending.Push(ns);
                        continue;
                    }

                    if (member is not INamedTypeSymbol type || type.IsImplicitlyDeclared)
                    {
                        continue;
                    }

                    pending.Push(type);
                    if (IsWrittenDeclaration(type) && !type.Locations.IsEmpty)
                    {
                        yield return type;
                    }
                }
            }
        }
    }
}
