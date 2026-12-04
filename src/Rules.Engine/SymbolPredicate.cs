using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Rules.Engine
{
    /// <summary>
    /// A predicate bound to a compilation. <paramref name="scope"/> is the innermost declaration
    /// around the thing being tested, where `in` starts looking: for a reference, the declaration
    /// the reference is written in; for a symbol on its own, the symbol's containing symbol.
    /// <paramref name="reference"/> is where the reference is, for a `custom` condition that
    /// takes a <see cref="Reference"/>; null when a symbol is tested on its own.
    /// <paramref name="place"/> is the document the occurrence is written in, for `file` under
    /// `in`; null when a symbol is tested on its own.
    /// </summary>
    internal delegate bool SymbolTest(ISymbol symbol, ISymbol? scope, ReferenceContext? reference, Place? place);

    /// <summary>
    /// Where an occurrence is written. `in` tests the declarations around the occurrence, and
    /// `file` there tests the document of the part of each declaration that holds it: a namespace
    /// or partial type declared in other documents too doesn't bring them along.
    /// </summary>
    internal sealed class Place
    {
        private Place(SyntaxTree tree, bool isAround)
        {
            Tree = tree;
            IsAround = isAround;
        }

        public SyntaxTree Tree { get; }

        /// <summary>Whether the symbol under test is a declaration around the occurrence.</summary>
        public bool IsAround { get; }

        public static Place? Of(SyntaxTree? tree) => tree == null ? null : new Place(tree, isAround: false);

        /// <summary>The same place, while `in` tests the declarations around it.</summary>
        public Place Around() => IsAround ? this : new Place(Tree, isAround: true);
    }

    /// <summary>

    /// <summary>
    /// A test over symbols, built by generated code and bound to a compilation once per
    /// compilation. Mirrors the conditions of grammar/rules.ebnf.
    /// </summary>
    public abstract class SymbolPredicate
    {
        /// <summary>
        /// A name: a namespace, a type (and types deriving from or implementing it), or a member
        /// (and its overrides). <paramref name="reference"/> is a dotted name using metadata arity
        /// for generics, e.g. "System.Collections.Generic.List`1". <paramref name="imports"/> are
        /// the rules file's `using` namespaces, searched when the reference doesn't resolve as
        /// written.
        /// </summary>
        public static SymbolPredicate Symbol(string reference, params string[] imports) => new SymbolReferencePredicate(reference, imports);

        public static SymbolPredicate Or(params SymbolPredicate[] operands) => new CombinedPredicate(operands, any: true);

        public static SymbolPredicate And(params SymbolPredicate[] operands) => new CombinedPredicate(operands, any: false);

        public static SymbolPredicate Not(SymbolPredicate operand) => new NotPredicate(operand);

        /// <summary>A symbol kind (`class`, `local function`), a bare modifier (`static`), `nested` or `any`.</summary>
        public static SymbolPredicate Keyword(string keyword) => new KeywordPredicate(SymbolKeywords.Test(keyword));

        /// <summary>`modifier M`: a declaration of the symbol spells the keyword.</summary>
        public static SymbolPredicate Modifier(string keyword) => new KeywordPredicate(symbol => Modifiers.Spells(symbol, keyword));

        /// <summary>Name tests: the symbol's simple name passes <paramref name="shape"/>.</summary>
        public static SymbolPredicate Named(NameShape shape) => new KeywordPredicate(symbol => shape.Matches(symbol.Name));

        /// <summary>`file "G"`: a declaration of the symbol is in a document whose name matches.</summary>
        public static SymbolPredicate File(string glob) => new FilePredicate(new FileGlob(glob));

        /// <summary>`derives P`: a class or record with a base class, however far up, that matches <paramref name="operand"/>.</summary>
        public static SymbolPredicate Derives(SymbolPredicate operand) => new RelationPredicate(operand, DerivesFrom);

        /// <summary>`implements P`: a type with an interface, direct or inherited, that matches <paramref name="operand"/>.</summary>
        public static SymbolPredicate Implements(SymbolPredicate operand) => new RelationPredicate(operand, Implemented);

        /// <summary>`returns P`: a method whose return type, or a property, field, parameter or local whose type, matches <paramref name="operand"/>.</summary>
        public static SymbolPredicate Returns(SymbolPredicate operand) => new RelationPredicate(operand, Returned);

        /// <summary>`in P`: a declaration around the scope, the scope itself included, matches <paramref name="operand"/>.</summary>
        public static SymbolPredicate In(SymbolPredicate operand) => new InPredicate(operand);

        /// <summary>`selector Name`: a named condition. It tests a symbol on its own wherever it is used.</summary>
        public static SymbolPredicate Selector(string name, SymbolPredicate condition) => new SelectorPredicate(name, condition);

        /// <summary>
        /// A dotted pattern with wildcards, matched against a symbol's fully qualified name. Each
        /// part is a name ("Contoso", or "IHandler`2" for an open generic), "*" for exactly one
        /// segment, or "**" for zero or more. Only namespaces, types and members have a fully
        /// qualified name; other symbols never match.
        /// </summary>
        public static SymbolPredicate Glob(params string[] parts) => new GlobPredicate(parts);

        /// <summary>
        /// `parameters (T, …)`: a method or indexer whose parameter types are <paramref name="types"/>,
        /// exactly and in order. With <paramref name="contains"/>, `parameters contains (T, …)`: each
        /// of <paramref name="types"/> is a parameter's type, in any order, as many times as listed.
        /// A parameter's type matches when it is the type itself, or a construction of a generic
        /// type definition such as "System.Collections.Generic.List`1". It may match as declared
        /// or as used, so `List&lt;int&gt;.Add` has a parameter of type int.
        /// </summary>
        public static SymbolPredicate Parameters(bool contains, params TypeName[] types) => new ParametersPredicate(contains, types);

        /// <summary>
        /// `attribute T`: a declaration with an attribute whose class is, or derives from, the
        /// attribute type <paramref name="reference"/> names. The name may leave out the
        /// "Attribute" suffix, as in C#. <paramref name="imports"/> work as for <see cref="Symbol"/>.
        /// </summary>
        public static SymbolPredicate Attribute(string reference, params string[] imports) => new AttributePredicate(reference, imports);

        /// <summary>
        /// `custom Name`, for `static bool Name(ISymbol symbol)` in the rules project. The
        /// generated analyzer class is partial, so the method lives beside it.
        /// </summary>
        public static SymbolPredicate Custom(Func<ISymbol, bool> test) => new CustomPredicate(_ => test);

        /// <summary>
        /// `custom Name`, for `static Func&lt;ISymbol, bool&gt; Name(Compilation compilation)`: the
        /// method runs once per compilation, for setup such as looking up a type, and returns the test.
        /// </summary>
        public static SymbolPredicate CustomSetup(Func<Compilation, Func<ISymbol, bool>> setup) => new CustomPredicate(setup);

        /// <summary>
        /// `custom Name`, for `static bool Name(Reference reference)`: a test of a reference, with
        /// its syntax, operation and semantic model.
        /// </summary>
        public static SymbolPredicate CustomReference(Func<Reference, bool> test) => new CustomReferencePredicate(_ => test);

        /// <summary>`custom Name`, for `static Func&lt;Reference, bool&gt; Name(Compilation compilation)`.</summary>
        public static SymbolPredicate CustomReferenceSetup(Func<Compilation, Func<Reference, bool>> setup) => new CustomReferencePredicate(setup);

        /// <summary>Whether the test reads its scope argument; when it doesn't, callers can skip computing it.</summary>
        public virtual bool UsesScope => false;

        /// <summary>Whether the test reads its reference argument; when it doesn't, callers can pass null.</summary>
        public virtual bool UsesReference => false;

        /// <summary>Resolves names against <paramref name="compilation"/> and returns a test of a symbol on its own.</summary>
        public Func<ISymbol, bool> Bind(Compilation compilation)
        {
            var test = BindTest(compilation);
            return symbol => test(symbol, symbol.ContainingSymbol, null, null);
        }

        /// <summary>Resolves names against <paramref name="compilation"/> and returns the test.</summary>
        internal SymbolTest BindTest(Compilation compilation) => Bind(new Binding(compilation));

        internal abstract SymbolTest Bind(Binding binding);

        /// <summary>The declarations around <paramref name="scope"/>, innermost first, up to the global namespace.</summary>
        public static IEnumerable<ISymbol> Around(ISymbol? scope)
        {
            for (var current = scope; current != null; current = current.ContainingSymbol)
            {
                if (current is INamespaceSymbol { IsGlobalNamespace: true } || current is IModuleSymbol || current is IAssemblySymbol)
                {
                    yield break;
                }

                // An accessor belongs to its property or event, which is the declaration around it.
                if (current is IMethodSymbol { AssociatedSymbol: { } associated })
                {
                    current = associated;
                }

                yield return current;
            }
        }

        /// <summary>Whether <paramref name="type"/> is <paramref name="target"/>, a construction of it, or derives from or implements it.</summary>
        internal static bool IsOrInherits(ITypeSymbol type, INamedTypeSymbol target)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, target))
                {
                    return true;
                }
            }

            return target.TypeKind == TypeKind.Interface
                && type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, target));
        }

        private static IEnumerable<ITypeSymbol> DerivesFrom(ISymbol symbol)
        {
            if (symbol is INamedTypeSymbol { TypeKind: TypeKind.Class } type)
            {
                for (var current = type.BaseType; current != null; current = current.BaseType)
                {
                    yield return current;
                }
            }
        }

        /// <summary>A type's interfaces, or for a type parameter, its constraints' interfaces.</summary>
        private static IEnumerable<ITypeSymbol> Implemented(ISymbol symbol)
        {
            if (symbol is ITypeParameterSymbol parameter)
            {
                // Roslyn gives a type parameter no interfaces of its own. C# forbids constraint cycles.
                foreach (var constraint in parameter.ConstraintTypes)
                {
                    if (constraint.TypeKind == TypeKind.Interface)
                    {
                        yield return constraint;
                    }

                    foreach (var inherited in Implemented(constraint))
                    {
                        yield return inherited;
                    }
                }
            }
            else if (symbol is ITypeSymbol type)
            {
                foreach (var @interface in type.AllInterfaces)
                {
                    yield return @interface;
                }
            }
        }

        private static IEnumerable<ITypeSymbol> Returned(ISymbol symbol)
        {
            var type = symbol switch
            {
                IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor } => null,
                IMethodSymbol method => method.ReturnType,
                IPropertySymbol property => property.Type,
                IFieldSymbol field => field.Type,
                IParameterSymbol parameter => parameter.Type,
                ILocalSymbol local => local.Type,
                _ => null,
            };

            return type == null ? Enumerable.Empty<ITypeSymbol>() : new[] { type };
        }

        /// <summary>What one compilation's binding shares: each selector binds once, however many conditions use it.</summary>
        internal sealed class Binding
        {
            private readonly Dictionary<SelectorPredicate, SymbolTest> _selectors = new Dictionary<SelectorPredicate, SymbolTest>();

            public Binding(Compilation compilation) => Compilation = compilation;

            public Compilation Compilation { get; }

            public SymbolTest Selector(SelectorPredicate selector)
            {
                if (!_selectors.TryGetValue(selector, out var test))
                {
                    // Bound through a forwarder, so a selector that refers to itself can't recurse forever here.
                    SymbolTest? bound = null;
                    _selectors[selector] = (symbol, scope, reference, place) => bound!(symbol, scope, reference, place);
                    var condition = selector.Condition.Bind(this);
                    // A selector tests a symbol on its own; under `in`, a declaration around the
                    // occurrence, so its own `in` still tests declarations around the occurrence.
                    bound = (symbol, _, _, place) => condition(symbol, symbol.ContainingSymbol, null, place is { IsAround: true } ? place : null);
                    test = _selectors[selector] = bound;
                }

                return test;
            }
        }

        private sealed class CombinedPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate[] _operands;
            private readonly bool _any;

            public CombinedPredicate(SymbolPredicate[] operands, bool any)
            {
                _operands = operands;
                _any = any;
            }

            public override bool UsesScope => _operands.Any(o => o.UsesScope);

            public override bool UsesReference => _operands.Any(o => o.UsesReference);

            internal override SymbolTest Bind(Binding binding)
            {
                var bound = _operands.Select(o => o.Bind(binding)).ToArray();
                return _any
                    ? (symbol, scope, reference, place) => bound.Any(test => test(symbol, scope, reference, place))
                    : (symbol, scope, reference, place) => bound.All(test => test(symbol, scope, reference, place));
            }
        }

        private sealed class NotPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate _operand;

            public NotPredicate(SymbolPredicate operand) => _operand = operand;

            public override bool UsesScope => _operand.UsesScope;

            public override bool UsesReference => _operand.UsesReference;

            internal override SymbolTest Bind(Binding binding)
            {
                var bound = _operand.Bind(binding);
                return (symbol, scope, reference, place) => !bound(symbol, scope, reference, place);
            }
        }

        /// <summary>
        /// `file "G"`. Under `in`, the declaration around the occurrence is in the occurrence's
        /// document; anywhere else, any declaration of the symbol counts.
        /// </summary>
        private sealed class FilePredicate : SymbolPredicate
        {
            private readonly FileGlob _file;

            public FilePredicate(FileGlob file) => _file = file;

            internal override SymbolTest Bind(Binding binding) => (symbol, _, _, place) =>
                place is { IsAround: true }
                    ? FileGlob.FileName(place.Tree) is { } name && _file.Matches(name, symbol.Name)
                    : _file.AnyDeclarationMatches(symbol);
        }

        private sealed class KeywordPredicate : SymbolPredicate
        {
            private readonly Func<ISymbol, bool> _test;

            public KeywordPredicate(Func<ISymbol, bool> test) => _test = test;

            internal override SymbolTest Bind(Binding binding) => (symbol, _, _, _) => _test(symbol);
        }

        private sealed class CustomPredicate : SymbolPredicate
        {
            private readonly Func<Compilation, Func<ISymbol, bool>> _setup;

            public CustomPredicate(Func<Compilation, Func<ISymbol, bool>> setup) => _setup = setup;

            internal override SymbolTest Bind(Binding binding)
            {
                var test = _setup(binding.Compilation);
                return (symbol, _, _, _) => test(symbol);
            }
        }

        /// <summary>
        /// A test of a reference. A symbol on its own has no reference, so the test fails there; the
        /// rules compiler allows it only among a reference occurrence's conditions.
        /// </summary>
        private sealed class CustomReferencePredicate : SymbolPredicate
        {
            private readonly Func<Compilation, Func<Reference, bool>> _setup;

            public CustomReferencePredicate(Func<Compilation, Func<Reference, bool>> setup) => _setup = setup;

            public override bool UsesReference => true;

            internal override SymbolTest Bind(Binding binding)
            {
                var test = _setup(binding.Compilation);
                return (symbol, _, reference, _) => reference != null && test(new Reference(symbol, reference));
            }
        }

        /// <summary>Tests the types a symbol relates to, each on its own.</summary>
        private sealed class RelationPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate _operand;
            private readonly Func<ISymbol, IEnumerable<ITypeSymbol>> _related;

            public RelationPredicate(SymbolPredicate operand, Func<ISymbol, IEnumerable<ITypeSymbol>> related)
            {
                _operand = operand;
                _related = related;
            }

            internal override SymbolTest Bind(Binding binding)
            {
                var operand = _operand.Bind(binding);
                return (symbol, _, _, _) => _related(symbol).Any(type => operand(type, type.ContainingSymbol, null, null));
            }
        }

        private sealed class InPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate _operand;

            public InPredicate(SymbolPredicate operand) => _operand = operand;

            public override bool UsesScope => true;

            internal override SymbolTest Bind(Binding binding)
            {
                var operand = _operand.Bind(binding);
                return (_, scope, _, place) => Around(scope).Any(declaration => operand(declaration, declaration.ContainingSymbol, null, place?.Around()));
            }
        }

        internal sealed class SelectorPredicate : SymbolPredicate
        {
            public SelectorPredicate(string name, SymbolPredicate condition)
            {
                Name = name;
                Condition = condition;
            }

            public string Name { get; }

            public SymbolPredicate Condition { get; }

            internal override SymbolTest Bind(Binding binding) => binding.Selector(this);
        }

        private sealed class SymbolReferencePredicate : SymbolPredicate
        {
            private readonly string _reference;
            private readonly string[] _imports;

            public SymbolReferencePredicate(string reference, string[] imports)
            {
                _reference = reference;
                _imports = imports;
            }

            internal override SymbolTest Bind(Binding binding)
            {
                var targets = SymbolResolver.Resolve(binding.Compilation, _reference, _imports);
                if (targets.IsEmpty)
                {
                    // The referenced library isn't part of this compilation: nothing can use it.
                    return (_, _, _, _) => false;
                }

                var namespaces = targets.OfType<INamespaceSymbol>().Select(n => n.ToDisplayString()).ToImmutableArray();
                var types = targets.OfType<INamedTypeSymbol>().ToImmutableArray();
                var members = targets.Where(t => !(t is INamedTypeSymbol) && !(t is INamespaceSymbol)).ToImmutableArray();
                return (symbol, _, _, _) => Matches(symbol, namespaces, types, members);
            }

            private static bool Matches(ISymbol symbol, ImmutableArray<string> namespaces, ImmutableArray<INamedTypeSymbol> types, ImmutableArray<ISymbol> members)
            {
                switch (symbol)
                {
                    case INamespaceSymbol ns:
                        // Namespaces from different assemblies are different symbols with one name.
                        return !namespaces.IsEmpty && namespaces.Contains(ns.ToDisplayString());
                    case ITypeSymbol type:
                        return !types.IsEmpty && types.Any(t => IsOrInherits(type, t));
                    default:
                        return !members.IsEmpty && members.Any(m => IsOrOverrides(symbol, m));
                }
            }

            private static bool IsOrOverrides(ISymbol symbol, ISymbol target)
            {
                if (symbol is IMethodSymbol { ReducedFrom: { } unreduced })
                {
                    symbol = unreduced;
                }

                for (var current = symbol; current != null; current = Overridden(current))
                {
                    if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, target))
                    {
                        return true;
                    }
                }

                return false;
            }

            private static ISymbol? Overridden(ISymbol symbol) => symbol switch
            {
                IMethodSymbol method => method.OverriddenMethod,
                IPropertySymbol property => property.OverriddenProperty,
                IEventSymbol @event => @event.OverriddenEvent,
                _ => null,
            };
        }

        private sealed class GlobPredicate : SymbolPredicate
        {
            private readonly (string Name, int Arity)[] _parts;

            public GlobPredicate(string[] parts) =>
                _parts = parts.Select(p => p == "*" || p == "**" ? (p, -1) : SymbolResolver.SplitArity(p)).ToArray();

            internal override SymbolTest Bind(Binding binding) =>
                (symbol, _, _, _) => QualifiedName(symbol) is { } name && Matches(0, name, 0);

            private bool Matches(int part, List<(string Name, int Arity)> name, int segment)
            {
                if (part == _parts.Length)
                {
                    return segment == name.Count;
                }

                var (pattern, arity) = _parts[part];
                if (pattern == "**")
                {
                    for (var next = segment; next <= name.Count; next++)
                    {
                        if (Matches(part + 1, name, next))
                        {
                            return true;
                        }
                    }

                    return false;
                }

                if (segment == name.Count)
                {
                    return false;
                }

                // A part without a generic suffix matches the name at any arity.
                var matches = pattern == "*" ||
                    (pattern == name[segment].Name && (arity == 0 || arity == name[segment].Arity));
                return matches && Matches(part + 1, name, segment + 1);
            }

            /// <summary>The segments of a namespace's, type's or member's fully qualified name, outermost first; null for any other symbol.</summary>
            private static List<(string Name, int Arity)>? QualifiedName(ISymbol symbol)
            {
                var segments = new List<(string, int)>();
                for (var current = symbol; !(current is INamespaceSymbol { IsGlobalNamespace: true }); current = current.ContainingSymbol)
                {
                    if (current == null || Segment(current) is not { } segment)
                    {
                        return null;
                    }

                    segments.Add(segment);
                }

                segments.Reverse();
                return segments.Count == 0 ? null : segments;
            }

            private static (string, int)? Segment(ISymbol symbol) => symbol switch
            {
                INamespaceSymbol ns => (ns.Name, 0),
                INamedTypeSymbol type => (type.Name, type.Arity),

                // As in C#, a constructor is named after its type.
                IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } constructor => (constructor.ContainingType.Name, 0),
                IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction } => null,
                IMethodSymbol { AssociatedSymbol: not null } => null,
                IMethodSymbol { ExplicitInterfaceImplementations: { Length: > 0 } implemented } => (implemented[0].Name, implemented[0].Arity),
                IMethodSymbol method => (method.Name, method.Arity),
                IPropertySymbol { ExplicitInterfaceImplementations: { Length: > 0 } implemented } => (implemented[0].Name, 0),
                IEventSymbol { ExplicitInterfaceImplementations: { Length: > 0 } implemented } => (implemented[0].Name, 0),
                IPropertySymbol or IFieldSymbol or IEventSymbol => (symbol.Name, 0),
                _ => null,
            };
        }

        private sealed class ParametersPredicate : SymbolPredicate
        {
            private readonly bool _contains;
            private readonly TypeName[] _types;

            public ParametersPredicate(bool contains, TypeName[] types)
            {
                _contains = contains;
                _types = types;
            }

            internal override SymbolTest Bind(Binding binding)
            {
                var types = _types
                    .Select(t => SymbolResolver.Resolve(binding.Compilation, t.Reference, t.Imports).OfType<ITypeSymbol>().ToImmutableArray())
                    .ToArray();
                if (types.Any(t => t.IsEmpty))
                {
                    // A type isn't part of this compilation, so no parameter has it.
                    return (_, _, _, _) => false;
                }

                return (symbol, _, _, _) => Signature(symbol) is { } signature && (_contains ? Contains(signature, types) : Exactly(signature, types));
            }

            /// <summary>Each parameter's type as used and as declared; null for a symbol without a parameter list.</summary>
            private static (ITypeSymbol Used, ITypeSymbol Declared)[]? Signature(ISymbol symbol)
            {
                switch (symbol)
                {
                    case IMethodSymbol { ReducedFrom: { } unreduced } reduced:
                        // `order.Save(x)` calls `Save(this Order order, X x)`: the receiver is the first parameter.
                        var used = new[] { reduced.ReceiverType! }.Concat(reduced.Parameters.Select(p => p.Type)).ToArray();
                        return used.Zip(unreduced.Parameters, (u, d) => (u, d.Type)).ToArray();
                    case IMethodSymbol method:
                        return method.Parameters.Zip(method.OriginalDefinition.Parameters, (u, d) => (u.Type, d.Type)).ToArray();
                    case IPropertySymbol { IsIndexer: true } indexer:
                        return indexer.Parameters.Zip(indexer.OriginalDefinition.Parameters, (u, d) => (u.Type, d.Type)).ToArray();
                    default:
                        return null;
                }
            }

            private static bool Exactly((ITypeSymbol Used, ITypeSymbol Declared)[] signature, ImmutableArray<ITypeSymbol>[] types) =>
                signature.Length == types.Length && signature.Select((p, i) => Matches(p, types[i])).All(m => m);

            private static bool Contains((ITypeSymbol Used, ITypeSymbol Declared)[] signature, ImmutableArray<ITypeSymbol>[] types)
            {
                var unused = signature.ToList();
                foreach (var type in types)
                {
                    var index = unused.FindIndex(p => Matches(p, type));
                    if (index < 0)
                    {
                        return false;
                    }

                    unused.RemoveAt(index);
                }

                return true;
            }

            private static bool Matches((ITypeSymbol Used, ITypeSymbol Declared) parameter, ImmutableArray<ITypeSymbol> types) =>
                types.Any(t => Is(parameter.Used, t) || Is(parameter.Declared, t));

            /// <summary>The type itself; for a generic type definition, any construction of it too.</summary>
            private static bool Is(ITypeSymbol type, ITypeSymbol target) =>
                SymbolEqualityComparer.Default.Equals(type, target)
                || target is INamedTypeSymbol { IsGenericType: true } definition
                    && SymbolEqualityComparer.Default.Equals(definition, definition.OriginalDefinition)
                    && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, definition);
        }

        private sealed class AttributePredicate : SymbolPredicate
        {
            private readonly string _reference;
            private readonly string[] _imports;

            public AttributePredicate(string reference, string[] imports)
            {
                _reference = reference;
                _imports = imports;
            }

            internal override SymbolTest Bind(Binding binding)
            {
                var types = SymbolResolver.ResolveAttribute(binding.Compilation, _reference, _imports);
                if (types.IsEmpty)
                {
                    return (_, _, _, _) => false;
                }

                return (symbol, _, _, _) => symbol.GetAttributes().Any(a => a.AttributeClass is { } type && types.Any(t => IsOrInherits(type, t)));
            }
        }
    }
}
