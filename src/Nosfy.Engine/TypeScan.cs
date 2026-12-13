using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
{
    /// <summary>
    /// One `on` line of a typeset's scan, with the `where` lines under it: the declarations it
    /// holds for, and the filters that bind the type variables there.
    /// </summary>
    public sealed class ScanLine
    {
        /// <param name="declaration">The `on` line and its `where` lines, with each type variable as `_`.</param>
        /// <param name="bindings">The `type=`, `return=` and `base=` filters that bind the variables; each must match.</param>
        /// <param name="requires">
        /// Groups of type names, as for <see cref="SymbolPredicate.Symbol"/>, from filters that must
        /// hold. A referenced assembly can declare a match only when, for each group, it is or
        /// references, at any depth, the assembly of one of the group's types; the scan skips any
        /// other. A group whose names name no type leaves the line nothing to match.
        /// </param>
        public ScanLine(SymbolPredicate declaration, TypeBinding[] bindings, string[][] requires)
        {
            Declaration = declaration;
            Bindings = bindings.ToImmutableArray();
            Requires = requires.Select(group => group.ToImmutableArray()).ToImmutableArray();
        }

        public SymbolPredicate Declaration { get; }

        public ImmutableArray<TypeBinding> Bindings { get; }

        public ImmutableArray<ImmutableArray<string>> Requires { get; }
    }

    /// <summary>
    /// A typeset's scan: the definitions of the types its variable binds to, in the declarations
    /// of the compilation and of the assemblies it references. The set is built the first time a
    /// test asks, once per compilation. A referenced assembly's set is kept with the assembly, so
    /// another compilation that shares the assembly, as the IDE's next one does, reuses it.
    /// </summary>
    internal sealed class ScanPredicate : SymbolPredicate
    {
        private readonly string _variable;
        private readonly ImmutableArray<ScanLine> _lines;

        /// <summary>Every variable the lines bind, the scan's own first.</summary>
        private readonly string[] _variables;

        private readonly ConditionalWeakTable<Compilation, Lazy<HashSet<ITypeSymbol>>> _sets = new ConditionalWeakTable<Compilation, Lazy<HashSet<ITypeSymbol>>>();

        private readonly ConditionalWeakTable<IAssemblySymbol, AssemblyScan> _assemblies = new ConditionalWeakTable<IAssemblySymbol, AssemblyScan>();

        public ScanPredicate(string variable, ScanLine[] lines, bool shareable)
        {
            _variable = variable;
            _lines = lines.ToImmutableArray();
            Shareable = shareable;
            _variables = new[] { variable }
                .Concat(_lines.SelectMany(line => line.Bindings).SelectMany(binding => Variables(binding.Reference)))
                .Distinct()
                .ToArray();
        }

        /// <summary>
        /// Whether what the lines find in a referenced assembly depends on that assembly alone, so
        /// another compilation that shares it may reuse it: no `custom` method, and no other scan,
        /// is among their tests.
        /// </summary>
        public bool Shareable { get; }

        internal override bool CallsCustom => _lines.Any(line => line.Declaration.CallsCustom);

        internal override SymbolTest Bind(Binding binding)
        {
            // The set is built later, on whichever thread asks first, so it binds on its own.
            var fresh = binding.Fresh();
            var set = _sets.GetValue(binding.Compilation, _ => new Lazy<HashSet<ITypeSymbol>>(() => Build(fresh), LazyThreadSafetyMode.ExecutionAndPublication));
            return (symbol, _, _, _) => symbol is ITypeSymbol type && Bindable(type) && set.Value.Contains(type.OriginalDefinition);
        }

        /// <summary>Only types are members, of any name.</summary>
        internal override Candidates CandidatesIn(Binding binding) =>
            new Candidates(types: null, members: new HashSet<string>(), constructed: new HashSet<string>(), inferredTypes: true, builders: false, SymbolKindsOf.AnyType);

        /// <summary>A type a variable may add to the set: a type parameter, or a type the compilation can't resolve, adds none.</summary>
        private static bool Bindable(ITypeSymbol type) => type.TypeKind is not (TypeKind.TypeParameter or TypeKind.Error);

        private static IEnumerable<string> Variables(string reference)
        {
            TypeArguments.Split(reference, out var arguments);
            return (arguments ?? Array.Empty<string>()).Where(TypeArguments.IsVariable);
        }

        private HashSet<ITypeSymbol> Build(Binding binding)
        {
            var found = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            var lines = _lines.Select((line, index) => Line.Bind(line, index, binding)).OfType<Line>().ToList();
            if (lines.Count == 0)
            {
                return found;
            }

            var compilation = binding.Compilation;
            new Walk(this, lines, compilation.Assembly, everything: true, found).Run();

            var reach = new Reach(compilation);
            foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            {
                var applicable = lines.Where(line => line.CanDeclare(assembly, reach)).ToList();
                if (applicable.Count > 0)
                {
                    found.UnionWith(ScanReferenced(assembly, applicable, assembly.GivesAccessTo(compilation.Assembly)));
                }
            }

            return found;
        }

        /// <summary>
        /// What the lines find in a referenced assembly, among the declarations the compilation
        /// sees: public and protected ones, and internal ones when the assembly gives the
        /// compilation access. Kept with the assembly, when <see cref="Shareable"/>, for as long as
        /// the same names resolve to the same types.
        /// </summary>
        private ImmutableArray<ITypeSymbol> ScanReferenced(IAssemblySymbol assembly, List<Line> lines, bool internals)
        {
            var key = new ScanKey(lines.Select(line => line.Index).ToImmutableArray(), lines.SelectMany(line => line.Resolved).ToImmutableArray(), internals);
            var holder = Shareable ? _assemblies.GetValue(assembly, _ => new AssemblyScan()) : null;
            if (holder?.Find(key) is { } kept)
            {
                return kept;
            }

            var found = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            new Walk(this, lines, assembly, everything: internals, found).Run();
            var types = found.ToImmutableArray();
            holder?.Keep(key, types);
            return types;
        }

        /// <summary>A line bound to a compilation.</summary>
        private sealed class Line
        {
            private Line(int index, SymbolTest declaration, ImmutableArray<Binder> binders, ImmutableArray<ImmutableHashSet<string>> requires, ImmutableArray<ISymbol> resolved)
            {
                Index = index;
                Declaration = declaration;
                Binders = binders;
                Requires = requires;
                Resolved = resolved;
            }

            public int Index { get; }

            public SymbolTest Declaration { get; }

            public ImmutableArray<Binder> Binders { get; }

            /// <summary>For each group of the line's requirements, the names of the assemblies that declare its types.</summary>
            public ImmutableArray<ImmutableHashSet<string>> Requires { get; }

            /// <summary>Every type the line's names resolve to, which a kept set was found with.</summary>
            public ImmutableArray<ISymbol> Resolved { get; }

            /// <returns>Null when nothing can match: a binding's type, or every type of a requirement, isn't in the compilation.</returns>
            public static Line? Bind(ScanLine line, int index, Binding binding)
            {
                var resolved = new List<ISymbol>();
                var binders = ImmutableArray.CreateBuilder<Binder>();
                foreach (var typeBinding in line.Bindings)
                {
                    var targets = binding.Resolve(TypeArguments.Split(typeBinding.Reference, out var references)).OfType<INamedTypeSymbol>().ToImmutableArray();
                    if (targets.IsEmpty || !TypeArguments.TryResolve(binding, references, out var arguments) || arguments == null)
                    {
                        return null;
                    }

                    resolved.AddRange(targets);
                    binders.Add(new Binder(typeBinding.Relation, targets, arguments));
                }

                var requires = ImmutableArray.CreateBuilder<ImmutableHashSet<string>>();
                foreach (var group in line.Requires)
                {
                    var types = group.SelectMany(name => binding.Resolve(TypeArguments.Split(name, out _))).OfType<ITypeSymbol>().ToList();
                    if (types.Count == 0)
                    {
                        return null;
                    }

                    resolved.AddRange(types);
                    requires.Add(types.Select(type => type.ContainingAssembly?.Identity.Name).OfType<string>().ToImmutableHashSet());
                }

                return new Line(index, line.Declaration.Bind(binding), binders.ToImmutable(), requires.ToImmutable(), resolved.ToImmutableArray());
            }

            /// <summary>Whether <paramref name="assembly"/> can declare what the line holds for: it reaches an assembly of each requirement.</summary>
            public bool CanDeclare(IAssemblySymbol assembly, Reach reach) =>
                Requires.All(group => group.Any(target => reach.Reaches(assembly.Identity.Name, target)));
        }

        /// <summary>A `type=`, `return=` or `base=` filter that binds variables, bound to a compilation.</summary>
        private sealed class Binder
        {
            public Binder(TypeRelation relation, ImmutableArray<INamedTypeSymbol> targets, TypeArguments arguments)
            {
                Relation = relation;
                Targets = targets;
                Arguments = arguments;
            }

            public TypeRelation Relation { get; }

            public ImmutableArray<INamedTypeSymbol> Targets { get; }

            public TypeArguments Arguments { get; }

            public IEnumerable<ITypeSymbol> Related(ISymbol symbol) => Relation switch
            {
                TypeRelation.Base => BasesOf(symbol),
                TypeRelation.Returns => Returned(symbol),
                _ => Held(symbol),
            };

            public bool IsTarget(INamedTypeSymbol type)
            {
                foreach (var target in Targets)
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
        /// Which assemblies reach which, through their references at any depth, by name: an
        /// assembly reaches itself, each it references, and each those reach.
        /// </summary>
        private sealed class Reach
        {
            private readonly Dictionary<string, HashSet<string>> _referencedBy = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            private readonly Dictionary<string, HashSet<string>> _reaching = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

            public Reach(Compilation compilation)
            {
                var seen = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
                var pending = new Stack<IAssemblySymbol>(compilation.SourceModule.ReferencedAssemblySymbols);
                while (pending.Count > 0)
                {
                    var assembly = pending.Pop();
                    if (!seen.Add(assembly))
                    {
                        continue;
                    }

                    foreach (var module in assembly.Modules)
                    {
                        foreach (var referenced in module.ReferencedAssemblySymbols)
                        {
                            if (!_referencedBy.TryGetValue(referenced.Identity.Name, out var by))
                            {
                                by = _referencedBy[referenced.Identity.Name] = new HashSet<string>(StringComparer.Ordinal);
                            }

                            by.Add(assembly.Identity.Name);
                            pending.Push(referenced);
                        }
                    }
                }
            }

            /// <summary>Whether the assembly named <paramref name="from"/> reaches the one named <paramref name="target"/>.</summary>
            public bool Reaches(string from, string target)
            {
                if (!_reaching.TryGetValue(target, out var reaching))
                {
                    // The assemblies that reach the target: it, and those that reference one that does.
                    reaching = _reaching[target] = new HashSet<string>(StringComparer.Ordinal) { target };
                    var pending = new Stack<string>();
                    pending.Push(target);
                    while (pending.Count > 0 && _referencedBy.TryGetValue(pending.Pop(), out var by))
                    {
                        foreach (var name in by)
                        {
                            if (reaching.Add(name))
                            {
                                pending.Push(name);
                            }
                        }
                    }
                }

                return reaching.Contains(from);
            }
        }

        /// <summary>The declarations of one assembly, each tested by each line.</summary>
        private sealed class Walk
        {
            private readonly ScanPredicate _scan;
            private readonly List<Line> _lines;
            private readonly IAssemblySymbol _assembly;
            private readonly bool _everything;
            private readonly HashSet<ITypeSymbol> _found;

            /// <param name="everything">Whether internal declarations count, as in the compilation's own source; private ones count only there.</param>
            public Walk(ScanPredicate scan, List<Line> lines, IAssemblySymbol assembly, bool everything, HashSet<ITypeSymbol> found)
            {
                _scan = scan;
                _lines = lines;
                _assembly = assembly;
                _everything = everything;
                _found = found;
            }

            public void Run()
            {
                var source = _assembly is ISourceAssemblySymbol;
                var pending = new Stack<INamespaceOrTypeSymbol>();
                pending.Push(_assembly.GlobalNamespace);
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

                        if (member.IsImplicitlyDeclared || !Visible(member, source))
                        {
                            continue;
                        }

                        Test(member);
                        if (member is INamedTypeSymbol type)
                        {
                            pending.Push(type);
                        }
                        else
                        {
                            foreach (var parameter in Parameters(member))
                            {
                                Test(parameter);
                            }
                        }
                    }
                }
            }

            /// <summary>The parameters a member declares: a method's, a constructor's, an indexer's. An accessor's belong to its property.</summary>
            private static ImmutableArray<IParameterSymbol> Parameters(ISymbol member) => member switch
            {
                IMethodSymbol { AssociatedSymbol: null } method => method.Parameters,
                IPropertySymbol { IsIndexer: true } indexer => indexer.Parameters,
                _ => ImmutableArray<IParameterSymbol>.Empty,
            };

            private bool Visible(ISymbol symbol, bool source) => source || symbol.DeclaredAccessibility switch
            {
                Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
                Accessibility.Internal or Accessibility.ProtectedAndInternal => _everything,
                _ => false,
            };

            private void Test(ISymbol symbol)
            {
                foreach (var line in _lines)
                {
                    if (!line.Declaration(symbol, symbol.ContainingSymbol, null, null))
                    {
                        continue;
                    }

                    foreach (var values in Bindings(line, symbol))
                    {
                        if (values.Get(_scan._variable) is { } bound && Bindable(bound))
                        {
                            _found.Add(bound.OriginalDefinition);
                        }
                    }
                }
            }

            /// <summary>
            /// Each binding of the variables the line's filters give the declaration: each
            /// construction of a filter's type among the related types binds, with the bindings of
            /// the filters before it, and a variable bound twice is bound to one type.
            /// </summary>
            private List<TypeValues> Bindings(Line line, ISymbol symbol)
            {
                var found = new List<TypeValues> { new TypeValues(_scan._variables) };
                foreach (var binder in line.Binders)
                {
                    var next = new List<TypeValues>();
                    foreach (var related in binder.Related(symbol))
                    {
                        if (related is not INamedTypeSymbol named || !binder.IsTarget(named))
                        {
                            continue;
                        }

                        foreach (var values in found)
                        {
                            foreach (var bound in binder.Arguments.Bindings(named.TypeArguments, values))
                            {
                                if (!next.Any(other => other.SameAs(bound)))
                                {
                                    next.Add(bound);
                                }
                            }
                        }
                    }

                    found = next;
                }

                return found;
            }
        }

        /// <summary>What a kept set was found with: the lines that applied, the types their names resolved to, and whether internals counted.</summary>
        private sealed class ScanKey
        {
            public ScanKey(ImmutableArray<int> lines, ImmutableArray<ISymbol> resolved, bool internals)
            {
                Lines = lines;
                Resolved = resolved;
                Internals = internals;
            }

            public ImmutableArray<int> Lines { get; }

            public ImmutableArray<ISymbol> Resolved { get; }

            public bool Internals { get; }

            public bool SameAs(ScanKey other) =>
                Internals == other.Internals
                && Lines.SequenceEqual(other.Lines)
                && Resolved.Length == other.Resolved.Length
                && Resolved.Zip(other.Resolved, (a, b) => SymbolEqualityComparer.Default.Equals(a, b)).All(same => same);
        }

        /// <summary>The set kept with a referenced assembly, with what it was found with.</summary>
        private sealed class AssemblyScan
        {
            private readonly object _gate = new object();
            private ScanKey? _key;
            private ImmutableArray<ITypeSymbol> _types;

            public ImmutableArray<ITypeSymbol>? Find(ScanKey key)
            {
                lock (_gate)
                {
                    return _key != null && _key.SameAs(key) ? _types : null;
                }
            }

            public void Keep(ScanKey key, ImmutableArray<ITypeSymbol> types)
            {
                lock (_gate)
                {
                    _key = key;
                    _types = types;
                }
            }
        }
    }
}
