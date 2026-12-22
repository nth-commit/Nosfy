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
        /// Checks a type written in source against each counterpart case. As a declaration that
        /// `of` matches, a `require` reports it without exactly one counterpart, at its identifier,
        /// with each counterpart found as an additional location. As a counterpart, a `forbid`
        /// reports it for each declaration `of` matches that it belongs to, at the base-list entry
        /// that brings C in. Of a rule's cases, the first that reports does.
        /// </summary>
        private static void AnalyzeCounterparts(SymbolAnalysisContext context, CounterpartRule[] rules)
        {
            var symbol = (INamedTypeSymbol)context.Symbol;
            if (!IsWrittenDeclaration(symbol) || symbol.Locations.IsEmpty)
            {
                return;
            }

            var place = Place.Of(symbol.Locations[0].SourceTree);
            foreach (var rule in rules)
            {
                foreach (var @case in rule.Cases)
                {
                    if (@case.Require ? Required(context, symbol, place, @case) : Forbidden(context, symbol, place, @case))
                    {
                        break;
                    }
                }
            }
        }

        /// <summary>A `require counterpart`: reports a declaration `of` matches without exactly one counterpart.</summary>
        private static bool Required(SymbolAnalysisContext context, INamedTypeSymbol symbol, Place? place, CounterpartCase @case)
        {
            if (!@case.Owner(symbol, symbol, null, place))
            {
                return false;
            }

            var found = @case.CounterpartsOf(symbol);
            if (found.Length == 1)
            {
                return false;
            }

            var shown = found.Select(Display).ToList();
            var additional = found.Select(t => t.Locations.FirstOrDefault(l => l.IsInSource)).OfType<Location>();
            var display = Display(symbol);
            context.ReportDiagnostic(DiagnosticArguments.Create(
                @case.Descriptor,
                symbol.Locations[0],
                @case.Number,
                display,
                shown.Count == 0 ? "none" : string.Join(", ", shown),
                DescribeSite(symbol),
                @case.Expected,
                DiagnosticArguments.NameOf(symbol),
                new[] { display },
                additional));
            return true;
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

        private static string Display(ISymbol symbol) => symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);

        private sealed class CounterpartRule
        {
            public CounterpartRule(RuleDefinition rule, CounterpartCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public CounterpartCase[] Cases { get; }
        }

        /// <summary>
        /// A counterpart case bound to a compilation. For a `require`, the counterparts are
        /// indexed the first time a declaration asks, once per compilation: each type of the
        /// compilation's source is a counterpart of each type its constructions of C bind the
        /// variable to. A referenced assembly can't use the compilation's types, so it holds no
        /// counterpart of a declaration a `require` checks.
        /// </summary>
        private sealed class CounterpartCase
        {
            private readonly string _variable;
            private readonly ImmutableArray<INamedTypeSymbol> _targets;
            private readonly TypeArguments _arguments;
            private readonly Lazy<Dictionary<ISymbol, List<INamedTypeSymbol>>>? _index;

            private CounterpartCase(int number, DiagnosticDescriptor descriptor, Counterpart effect, SymbolTest counterpart, SymbolTest owner, ImmutableArray<INamedTypeSymbol> targets, TypeArguments arguments, Compilation compilation)
            {
                Number = number;
                Descriptor = descriptor;
                Require = effect.Require;
                Expected = effect.Expected;
                Counterpart = counterpart;
                Owner = owner;
                _variable = effect.Variable;
                _targets = targets;
                _arguments = arguments;
                if (Require)
                {
                    _index = new Lazy<Dictionary<ISymbol, List<INamedTypeSymbol>>>(() => Index(compilation), LazyThreadSafetyMode.ExecutionAndPublication);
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

            /// <returns>Null when C names no type the compilation has, so nothing can be a counterpart.</returns>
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

            /// <summary>The counterparts of a declaration, other than itself, in the order of their names.</summary>
            public ImmutableArray<INamedTypeSymbol> CounterpartsOf(INamedTypeSymbol declaration) =>
                _index!.Value.TryGetValue(declaration.OriginalDefinition, out var found)
                    ? found.Where(t => !SymbolEqualityComparer.Default.Equals(t, declaration.OriginalDefinition)).OrderBy(Display, StringComparer.Ordinal).ToImmutableArray()
                    : ImmutableArray<INamedTypeSymbol>.Empty;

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

            /// <summary>A type the variable may stand for: a type parameter, or a type the compilation can't resolve, has no counterparts.</summary>
            private static bool Bindable(ITypeSymbol type) => type.TypeKind is not (TypeKind.TypeParameter or TypeKind.Error);

            private Dictionary<ISymbol, List<INamedTypeSymbol>> Index(Compilation compilation)
            {
                var index = new Dictionary<ISymbol, List<INamedTypeSymbol>>(SymbolEqualityComparer.Default);

                // A referenced assembly can't use the compilation's types, so only its source can hold their counterparts.
                Walk(compilation.Assembly, index);
                return index;
            }

            /// <summary>The types of the compilation's source, nested ones included.</summary>
            private void Walk(IAssemblySymbol assembly, Dictionary<ISymbol, List<INamedTypeSymbol>> index)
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
                        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Interface))
                        {
                            continue;
                        }

                        var owners = OwnersOf(type);
                        if (owners.Count == 0 || !Counterpart(type, type, null, Place.Of(type.Locations.FirstOrDefault(l => l.IsInSource)?.SourceTree)))
                        {
                            continue;
                        }

                        foreach (var (owner, _) in owners)
                        {
                            if (!index.TryGetValue(owner.OriginalDefinition, out var list))
                            {
                                list = index[owner.OriginalDefinition] = new List<INamedTypeSymbol>();
                            }

                            if (!list.Contains(type, SymbolEqualityComparer.Default))
                            {
                                list.Add(type);
                            }
                        }
                    }
                }
            }

        }
    }
}
