using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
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
    /// A predicate bound to a compilation, for a symbol on its own, where type arguments that are
    /// type variables match the types in <paramref name="values"/>. A `require`'s occurrence
    /// runs as one, once for each match of the conditions that bind its variables.
    /// </summary>
    internal delegate bool VariableTest(ISymbol symbol, TypeValues values);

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
    /// compilation. Mirrors the conditions of nosfy.ebnf.
    /// </summary>
    public abstract class SymbolPredicate
    {
        /// <summary>
        /// A name: a namespace, a type and its constructions, or a member, its overrides and its implementations.
        /// <paramref name="reference"/> is a dotted name using metadata arity for generics, e.g.
        /// "System.Collections.Generic.List`1". A type's subtypes don't match; `any X` is X or
        /// <see cref="Base"/> of X.
        /// </summary>
        public static SymbolPredicate Symbol(string reference) => new SymbolReferencePredicate(reference);

        public static SymbolPredicate Or(params SymbolPredicate[] operands) => new CombinedPredicate(operands, any: true);

        public static SymbolPredicate And(params SymbolPredicate[] operands) => new CombinedPredicate(operands, any: false);

        public static SymbolPredicate Not(SymbolPredicate operand) => new NotPredicate(operand);

        /// <summary>A symbol kind (`class`, `local_function`), a bare modifier (`static`), `nested` or `any`.</summary>
        public static SymbolPredicate Keyword(string keyword) => new KeywordPredicate(SymbolKeywords.Test(keyword), SymbolKindsOf.Keyword(keyword));

        /// <summary>`modifier=K`: the symbol's declaration writes the keyword.</summary>
        public static SymbolPredicate Modifier(string keyword) => new KeywordPredicate(symbol => Modifiers.Writes(symbol, keyword));

        /// <summary>Name tests: the symbol's simple name passes <paramref name="shape"/>.</summary>
        public static SymbolPredicate Named(NameShape shape) => new KeywordPredicate(symbol => shape.Matches(symbol.Name));

        /// <summary>`file "G"`: a declaration of the symbol is in a document whose name matches.</summary>
        public static SymbolPredicate File(string glob) => new FilePredicate(new FileGlob(glob));

        /// <summary>
        /// `base P`: a type with a base class or an interface, at any depth, that matches
        /// <paramref name="operand"/>, each tested on its own. A type parameter has its constraints.
        /// </summary>
        public static SymbolPredicate Base(SymbolPredicate operand) => new RelationPredicate(operand, BasesOf, relatesTypes: true);

        /// <summary>`return=P`: a method, local function or delegate whose return type matches <paramref name="operand"/>.</summary>
        public static SymbolPredicate Returns(SymbolPredicate operand) => new RelationPredicate(operand, Returned, relatesTypes: false);

        /// <summary>`type=P`: a property, field, parameter, local or event whose type matches <paramref name="operand"/>.</summary>
        public static SymbolPredicate ValueType(SymbolPredicate operand) => new RelationPredicate(operand, Held, relatesTypes: false);

        /// <summary>`inside P`: a declaration around the scope, the scope itself included, matches <paramref name="operand"/>.</summary>
        public static SymbolPredicate In(SymbolPredicate operand) => new InPredicate(operand);

        /// <summary>
        /// `declared in P`: a declaration around the symbol, up to the namespaces, matches
        /// <paramref name="operand"/>. The symbol itself doesn't count, and neither does the place
        /// an occurrence of it is written.
        /// </summary>
        public static SymbolPredicate DeclaredIn(SymbolPredicate operand) => new DeclaredInPredicate(operand);

        /// <summary>`selector Name`: a named condition. It tests a symbol on its own wherever it is used.</summary>
        public static SymbolPredicate Selector(string name, SymbolPredicate condition) => new SelectorPredicate(name, condition);

        /// <summary>
        /// A typeset's scan, as in `typeset Entity = $T` with `on` lines under it: a type whose
        /// definition <paramref name="variable"/> binds to in a declaration that one of
        /// <paramref name="lines"/> holds for, in the compilation or an assembly it references.
        /// The set is built on first use, once per compilation. Give it to <see cref="Selector"/>
        /// for its name, which a type argument or a parameter list refers to as "@Name".
        /// </summary>
        /// <param name="variable">The variable whose types are members, as in "$T".</param>
        /// <param name="shareable">
        /// Whether what the lines find in a referenced assembly depends on that assembly alone, so
        /// that another compilation sharing the assembly reuses it: the lines call no `custom`
        /// method and use no other scan.
        /// </param>
        public static SymbolPredicate Scan(string variable, bool shareable, params ScanLine[] lines) => new ScanPredicate(variable, lines, shareable);

        /// <summary>
        /// A dotted pattern with wildcards, matched against a symbol's fully qualified name. Each
        /// part is a name ("Contoso", or "IHandler`2" for an open generic), "*" for exactly one
        /// segment, or "**" for zero or more. Only namespaces, types and members have a fully
        /// qualified name; other symbols never match.
        /// </summary>
        public static SymbolPredicate Glob(params string[] parts) => new GlobPredicate(parts);

        /// <summary>
        /// A parameter list, as in `M(string, int)` or `M(.., Order, ..)`: a method or indexer whose
        /// parameter types match <paramref name="pattern"/> in order, where
        /// <see cref="AnyParameters"/> stands for any run of parameters, none included. A
        /// parameter's type matches when it is the type itself, or a construction of a generic
        /// type definition such as "System.Collections.Generic.List`1". It may match as declared
        /// or as used, so `List&lt;int&gt;.Add` has a parameter of type int.
        /// </summary>
        public static SymbolPredicate Parameters(params string[] pattern) => new ParametersPredicate(pattern);

        /// <summary>Whether a construction of <paramref name="symbol"/> could match each parameter list; see <see cref="Overloads"/>.</summary>
        internal static bool ParametersCanMatch(Binding binding, ISymbol symbol, IEnumerable<string[]> lists) => ParametersPredicate.CanMatch(binding, symbol, lists);

        /// <summary>`..` in a parameter list: any run of parameters.</summary>
        public const string AnyParameters = "..";

        /// <summary>
        /// `attribute=T`: a declaration with an attribute whose class matches <paramref name="type"/>,
        /// tested on its own.
        /// </summary>
        public static SymbolPredicate Attribute(SymbolPredicate type) => new AttributePredicate(type);

        /// <summary>
        /// An attribute type's name in `attribute=`: the type <paramref name="reference"/> names,
        /// exactly. The name may leave out the "Attribute" suffix, as in C#.
        /// </summary>
        public static SymbolPredicate AttributeType(string reference) => new AttributeTypePredicate(reference);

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

        /// <summary>`custom Name`, for `static bool Name(StringContent content)`: a test of a line of a string's contents.</summary>
        public static SymbolPredicate CustomStringContent(Func<StringContent, bool> test) => new CustomStringContentPredicate(_ => test);

        /// <summary>`custom Name`, for `static Func&lt;StringContent, bool&gt; Name(Compilation compilation)`.</summary>
        public static SymbolPredicate CustomStringContentSetup(Func<Compilation, Func<StringContent, bool>> setup) => new CustomStringContentPredicate(setup);

        /// <summary>
        /// `expression`: the reference or conversion is inside a lambda that C# converts to an
        /// expression tree, or inside a lambda nested in one. A symbol on its own has no place, so
        /// the test fails there; the rules compiler allows it only among such an occurrence's conditions.
        /// </summary>
        public static SymbolPredicate InExpression() => new InExpressionPredicate();

        /// <summary>
        /// `via M`: the conversion's value is an argument of a method, constructor, indexer or
        /// delegate that <paramref name="method"/> accepts, tested on its own. An extension
        /// method's receiver is its first argument. A conversion that isn't an argument goes via nothing.
        /// </summary>
        public static SymbolPredicate Via(SymbolPredicate method) => new ViaPredicate(method);

        /// <summary>Whether the test reads its scope argument; when it doesn't, callers can skip computing it.</summary>
        public virtual bool UsesScope => false;

        /// <summary>Whether the test reads its reference argument; when it doesn't, callers can pass null.</summary>
        public virtual bool UsesReference => false;

        /// <summary>
        /// Whether the test calls a `custom` method. Such a test costs what the rules project's
        /// code costs, and may assume the conditions beside it hold, so it runs after them.
        /// </summary>
        internal virtual bool CallsCustom => false;

        /// <summary>
        /// Resolves names against <paramref name="compilation"/> and returns a test of a symbol on
        /// its own. A scan typeset that a type argument or a parameter list names, as "@Name", is
        /// found among <paramref name="selectors"/>; without them, it holds for no type.
        /// </summary>
        public Func<ISymbol, bool> Bind(Compilation compilation, ImmutableArray<SymbolPredicate> selectors = default)
        {
            var test = Bind(new Binding(compilation, selectors));
            return symbol => test(symbol, symbol.ContainingSymbol, null, null);
        }

        internal abstract SymbolTest Bind(Binding binding);

        /// <summary>
        /// Resolves names against <paramref name="binding"/>'s compilation and returns a test of a
        /// symbol on its own, where type variables match the types they are bound to. Only names,
        /// relations, `not` and `or` and AND among them hold variables; any other test ignores them.
        /// </summary>
        internal virtual VariableTest BindVariables(Binding binding)
        {
            var test = Bind(binding);
            return (symbol, _) => test(symbol, symbol.ContainingSymbol, null, null);
        }

        /// <summary>
        /// What the test bound to <paramref name="binding"/>'s compilation can match, as far as
        /// names tell. Any symbol the test accepts is among them.
        /// </summary>
        internal virtual Candidates CandidatesIn(Binding binding) => Candidates.Any;

        /// <summary>
        /// The declaration at <paramref name="symbol"/>: the symbol itself, or for an accessor, its
        /// property or event. Null at the global namespace, a module or an assembly. The
        /// declarations around a scope are this declaration of the scope, then of each one's
        /// containing symbol, innermost first.
        /// </summary>
        public static ISymbol? DeclarationAt(ISymbol? symbol) => symbol switch
        {
            null or INamespaceSymbol { IsGlobalNamespace: true } or IModuleSymbol or IAssemblySymbol => null,
            IMethodSymbol { AssociatedSymbol: { } associated } => associated,
            _ => symbol,
        };

        /// <summary>Whether <paramref name="type"/> is <paramref name="target"/>, a construction of it, or derives from or implements it.</summary>
        internal static bool IsOrInherits(ITypeSymbol type, INamedTypeSymbol target) => IsOrInherits(type, target, null, null);

        /// <summary>
        /// Whether <paramref name="type"/> is <paramref name="target"/>, a construction of it, or
        /// derives from or implements it, where the construction's type arguments match
        /// <paramref name="arguments"/> when there are any, with type variables bound to
        /// <paramref name="values"/>.
        /// </summary>
        private static bool IsOrInherits(ITypeSymbol type, INamedTypeSymbol target, TypeArguments? arguments, TypeValues? values)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                if (IsConstruction(current, target, arguments, values))
                {
                    return true;
                }
            }

            if (target.TypeKind != TypeKind.Interface)
            {
                return false;
            }

            foreach (var @interface in type.AllInterfaces)
            {
                if (IsConstruction(@interface, target, arguments, values))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsConstruction(ITypeSymbol type, INamedTypeSymbol target, TypeArguments? arguments, TypeValues? values) =>
            SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, target) && (arguments == null || arguments.Match(type, values));

        /// <summary>
        /// A type's base classes, however far up, then its interfaces, directly or not. A type
        /// parameter's are its constraint types and theirs.
        /// </summary>
        internal static IEnumerable<ITypeSymbol> BasesOf(ISymbol symbol)
        {
            if (symbol is ITypeParameterSymbol parameter)
            {
                // Roslyn gives a type parameter no bases of its own. C# forbids constraint cycles.
                foreach (var constraint in parameter.ConstraintTypes)
                {
                    yield return constraint;
                    foreach (var inherited in BasesOf(constraint))
                    {
                        yield return inherited;
                    }
                }
            }
            else if (symbol is ITypeSymbol type)
            {
                for (var current = type.BaseType; current != null; current = current.BaseType)
                {
                    yield return current;
                }

                foreach (var @interface in type.AllInterfaces)
                {
                    yield return @interface;
                }
            }
        }

        internal static IEnumerable<ITypeSymbol> Returned(ISymbol symbol)
        {
            var type = symbol switch
            {
                IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor } => null,
                IMethodSymbol method => method.ReturnType,
                INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { } invoke } => invoke.ReturnType,
                _ => null,
            };

            return type == null ? Enumerable.Empty<ITypeSymbol>() : new[] { type };
        }

        internal static IEnumerable<ITypeSymbol> Held(ISymbol symbol)
        {
            var type = symbol switch
            {
                IPropertySymbol property => property.Type,
                IFieldSymbol field => field.Type,
                IParameterSymbol parameter => parameter.Type,
                ILocalSymbol local => local.Type,
                IEventSymbol @event => @event.Type,
                _ => null,
            };

            return type == null ? Enumerable.Empty<ITypeSymbol>() : new[] { type };
        }

        /// <summary>
        /// What one compilation's binding shares: each selector binds once, however many conditions
        /// use it. It isn't safe to share between threads: bind with it while setting up, and make
        /// another with <see cref="Fresh"/> for work done later.
        /// </summary>
        internal sealed class Binding
        {
            private readonly Dictionary<SelectorPredicate, SymbolTest> _selectors = new Dictionary<SelectorPredicate, SymbolTest>();
            private readonly Dictionary<SelectorPredicate, Candidates> _selectorCandidates = new Dictionary<SelectorPredicate, Candidates>();
            private readonly Dictionary<string, ImmutableArray<ISymbol>> _resolved = new Dictionary<string, ImmutableArray<ISymbol>>();

            /// <summary>The rule set's selectors and typesets, where a typeset's marker, as "@Entity", finds its scan.</summary>
            private readonly ImmutableArray<SymbolPredicate> _named;

            /// <param name="named">The rule set's selectors and typesets; default for none.</param>
            public Binding(Compilation compilation, ImmutableArray<SymbolPredicate> named = default)
            {
                Compilation = compilation;
                _named = named.IsDefault ? ImmutableArray<SymbolPredicate>.Empty : named;
            }

            public Compilation Compilation { get; }

            /// <summary>A binding of the same compilation and names that shares nothing with this one, for another thread.</summary>
            public Binding Fresh() => new Binding(Compilation, _named);

            /// <summary>
            /// The test of the typeset a marker names, as "@Entity" in a type argument or a parameter
            /// list: a scan, whose members only analysis finds. Null when the rule set has none of the name.
            /// </summary>
            public SymbolTest? Typeset(string name)
            {
                foreach (var named in _named)
                {
                    if (named is SelectorPredicate selector && selector.Name == name)
                    {
                        return Selector(selector);
                    }
                }

                return null;
            }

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

            public Candidates SelectorCandidates(SelectorPredicate selector)
            {
                if (!_selectorCandidates.TryGetValue(selector, out var candidates))
                {
                    // A selector that refers to itself sees Any while its own candidates are worked out.
                    _selectorCandidates[selector] = Candidates.Any;
                    candidates = _selectorCandidates[selector] = selector.Condition.CandidatesIn(this);
                }

                return candidates;
            }

            /// <summary>What a reference resolves to, resolved once however many conditions ask.</summary>
            public ImmutableArray<ISymbol> Resolve(string reference)
            {
                if (!_resolved.TryGetValue(reference, out var symbols))
                {
                    symbols = _resolved[reference] = SymbolResolver.Resolve(Compilation, reference);
                }

                return symbols;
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

            internal override bool CallsCustom => _operands.Any(o => o.CallsCustom);

            /// <summary>
            /// Operands that call a `custom` method run last, in the order written, whichever
            /// order the rules file gives: they see only symbols the other operands accept.
            /// </summary>
            internal override SymbolTest Bind(Binding binding)
            {
                var ordered = _operands.Where(o => !o.CallsCustom).Concat(_operands.Where(o => o.CallsCustom));
                var bound = ordered.Select(o => o.Bind(binding)).ToArray();
                return _any
                    ? (symbol, scope, reference, place) =>
                    {
                        foreach (var test in bound)
                        {
                            if (test(symbol, scope, reference, place))
                            {
                                return true;
                            }
                        }

                        return false;
                    }
                    : (symbol, scope, reference, place) =>
                    {
                        foreach (var test in bound)
                        {
                            if (!test(symbol, scope, reference, place))
                            {
                                return false;
                            }
                        }

                        return true;
                    };
            }

            internal override VariableTest BindVariables(Binding binding)
            {
                var ordered = _operands.Where(o => !o.CallsCustom).Concat(_operands.Where(o => o.CallsCustom));
                var bound = ordered.Select(o => o.BindVariables(binding)).ToArray();
                return _any
                    ? (symbol, values) =>
                    {
                        foreach (var test in bound)
                        {
                            if (test(symbol, values))
                            {
                                return true;
                            }
                        }

                        return false;
                    }
                    : (symbol, values) =>
                    {
                        foreach (var test in bound)
                        {
                            if (!test(symbol, values))
                            {
                                return false;
                            }
                        }

                        return true;
                    };
            }

            internal override Candidates CandidatesIn(Binding binding)
            {
                var operands = _operands.Select(o => o.CandidatesIn(binding));
                return _any ? Candidates.Union(operands) : Candidates.Intersection(operands);
            }
        }

        private sealed class NotPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate _operand;

            public NotPredicate(SymbolPredicate operand) => _operand = operand;

            public override bool UsesScope => _operand.UsesScope;

            public override bool UsesReference => _operand.UsesReference;

            internal override bool CallsCustom => _operand.CallsCustom;

            internal override SymbolTest Bind(Binding binding)
            {
                var bound = _operand.Bind(binding);
                return (symbol, scope, reference, place) => !bound(symbol, scope, reference, place);
            }

            internal override VariableTest BindVariables(Binding binding)
            {
                var bound = _operand.BindVariables(binding);
                return (symbol, values) => !bound(symbol, values);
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
            private readonly SymbolKinds _kinds;

            public KeywordPredicate(Func<ISymbol, bool> test, SymbolKinds kinds = SymbolKinds.All)
            {
                _test = test;
                _kinds = kinds;
            }

            internal override SymbolTest Bind(Binding binding) => (symbol, _, _, _) => _test(symbol);

            internal override Candidates CandidatesIn(Binding binding) => Candidates.OfKinds(_kinds);
        }

        private sealed class CustomPredicate : SymbolPredicate
        {
            private readonly Func<Compilation, Func<ISymbol, bool>> _setup;

            public CustomPredicate(Func<Compilation, Func<ISymbol, bool>> setup) => _setup = setup;

            internal override bool CallsCustom => true;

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

            internal override bool CallsCustom => true;

            public override bool UsesReference => true;

            internal override SymbolTest Bind(Binding binding)
            {
                var test = _setup(binding.Compilation);
                return (symbol, _, reference, _) => reference != null && test(new Reference(symbol, reference));
            }
        }

        /// <summary>
        /// A test of a line of string content. Anywhere else there is no line, so the test fails;
        /// the rules compiler allows it only under `forbid string_content`.
        /// </summary>
        private sealed class CustomStringContentPredicate : SymbolPredicate
        {
            private readonly Func<Compilation, Func<StringContent, bool>> _setup;

            public CustomStringContentPredicate(Func<Compilation, Func<StringContent, bool>> setup) => _setup = setup;

            internal override bool CallsCustom => true;

            public override bool UsesReference => true;

            internal override SymbolTest Bind(Binding binding)
            {
                var test = _setup(binding.Compilation);
                return (_, _, reference, _) => reference?.Content is { } content && test(content);
            }
        }

        private sealed class InExpressionPredicate : SymbolPredicate
        {
            public override bool UsesReference => true;

            internal override SymbolTest Bind(Binding binding) => (_, _, reference, _) => reference != null && reference.InExpressionTree;
        }

        private sealed class ViaPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate _method;

            public ViaPredicate(SymbolPredicate method) => _method = method;

            public override bool UsesReference => true;

            internal override bool CallsCustom => _method.CallsCustom;

            internal override SymbolTest Bind(Binding binding)
            {
                if (_method.CandidatesIn(binding).IsNone)
                {
                    return (_, _, _, _) => false;
                }

                var method = _method.Bind(binding);
                return (_, _, reference, _) => reference?.Via is { } receiver && method(receiver, receiver.ContainingSymbol, null, null);
            }
        }

        /// <summary>Tests the types a symbol relates to, each on its own.</summary>
        private sealed class RelationPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate _operand;
            private readonly Func<ISymbol, IEnumerable<ITypeSymbol>> _related;
            private readonly bool _relatesTypes;

            internal override bool CallsCustom => _operand.CallsCustom;

            /// <param name="relatesTypes">Whether only types have related types; otherwise only symbols that aren't types do.</param>
            public RelationPredicate(SymbolPredicate operand, Func<ISymbol, IEnumerable<ITypeSymbol>> related, bool relatesTypes)
            {
                _operand = operand;
                _related = related;
                _relatesTypes = relatesTypes;
            }

            internal override SymbolTest Bind(Binding binding)
            {
                var operand = _operand.Bind(binding);
                if (_operand.CandidatesIn(binding).IsNone)
                {
                    return (_, _, _, _) => false;
                }

                return (symbol, _, _, _) => _related(symbol).Any(type => operand(type, type.ContainingSymbol, null, null));
            }

            internal override VariableTest BindVariables(Binding binding)
            {
                if (_operand.CandidatesIn(binding).IsNone)
                {
                    return (_, _) => false;
                }

                var operand = _operand.BindVariables(binding);
                return (symbol, values) =>
                {
                    foreach (var type in _related(symbol))
                    {
                        if (operand(type, values))
                        {
                            return true;
                        }
                    }

                    return false;
                };
            }

            internal override Candidates CandidatesIn(Binding binding)
            {
                if (_operand.CandidatesIn(binding).IsNone)
                {
                    return Candidates.None;
                }

                // Only classes derive; a type parameter implements its constraints' interfaces.
                var none = new HashSet<string>();
                return _relatesTypes
                    ? new Candidates(types: null, members: none, constructed: none, inferredTypes: true, builders: false, SymbolKindsOf.AnyType)
                    : new Candidates(types: none, members: null, constructed: none, inferredTypes: false, builders: true,
                        SymbolKinds.Method | SymbolKinds.LocalFunction | SymbolKinds.Other | SymbolKinds.Property | SymbolKinds.Fields | SymbolKinds.Parameter | SymbolKinds.Locals);
            }
        }

        private sealed class DeclaredInPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate _operand;

            public DeclaredInPredicate(SymbolPredicate operand) => _operand = operand;

            internal override bool CallsCustom => _operand.CallsCustom;

            internal override SymbolTest Bind(Binding binding)
            {
                var operand = _operand.Bind(binding);
                if (_operand.CandidatesIn(binding).IsNone)
                {
                    return (_, _, _, _) => false;
                }

                return (symbol, _, _, place) =>
                {
                    // Under `inside`, the declarations around the occurrence keep the occurrence's document.
                    var around = place is { IsAround: true } ? place : null;
                    for (var declaration = DeclarationAt(symbol.ContainingSymbol); declaration != null; declaration = DeclarationAt(declaration.ContainingSymbol))
                    {
                        if (operand(declaration, declaration.ContainingSymbol, null, around))
                        {
                            return true;
                        }
                    }

                    return false;
                };
            }

            /// <summary>`declared in` tests the declarations around the symbol, so it tells nothing of the symbol's name.</summary>
            internal override Candidates CandidatesIn(Binding binding) =>
                _operand.CandidatesIn(binding).IsNone ? Candidates.None : Candidates.Any;
        }

        private sealed class InPredicate : SymbolPredicate
        {
            private readonly SymbolPredicate _operand;

            public InPredicate(SymbolPredicate operand) => _operand = operand;

            public override bool UsesScope => true;

            internal override bool CallsCustom => _operand.CallsCustom;

            internal override SymbolTest Bind(Binding binding)
            {
                var operand = _operand.Bind(binding);
                if (_operand.CandidatesIn(binding).IsNone)
                {
                    return (_, _, _, _) => false;
                }

                return (_, scope, _, place) =>
                {
                    var around = place?.Around();
                    for (var declaration = DeclarationAt(scope); declaration != null; declaration = DeclarationAt(declaration.ContainingSymbol))
                    {
                        if (operand(declaration, declaration.ContainingSymbol, null, around))
                        {
                            return true;
                        }
                    }

                    return false;
                };
            }

            /// <summary>
            /// `in` tests declarations around the scope, which may not be the symbol under test, so
            /// it tells nothing of the symbol's name; it can only rule everything out.
            /// </summary>
            internal override Candidates CandidatesIn(Binding binding) =>
                _operand.CandidatesIn(binding).IsNone ? Candidates.None : Candidates.Any;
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

            // The rules compiler rejects a selector that refers to itself, so this ends.
            internal override bool CallsCustom => Condition.CallsCustom;

            internal override SymbolTest Bind(Binding binding) => binding.Selector(this);

            internal override Candidates CandidatesIn(Binding binding) => binding.SelectorCandidates(this);
        }

        /// <summary>Whether a method can be a collection builder's: static, with a ReadOnlySpan last.</summary>
        private static bool IsBuilder(ISymbol member) =>
            member is IMethodSymbol { IsStatic: true, Parameters.Length: > 0 } method
            && method.Parameters[method.Parameters.Length - 1].Type is INamedTypeSymbol { Name: "ReadOnlySpan" };

        private sealed class SymbolReferencePredicate : SymbolPredicate
        {
            private readonly string _reference;
            private readonly string[]? _arguments;

            public SymbolReferencePredicate(string reference)
            {
                _reference = reference;
                TypeArguments.Split(reference, out _arguments);
            }

            internal override SymbolTest Bind(Binding binding)
            {
                // A reference with type arguments resolves to its generic definition.
                var targets = binding.Resolve(_reference);
                if (targets.IsEmpty || !TypeArguments.TryResolve(binding, _arguments, out var arguments))
                {
                    // The referenced library, or a type argument's, isn't part of this compilation: nothing can use it.
                    return (_, _, _, _) => false;
                }

                var namespaces = targets.OfType<INamespaceSymbol>().Select(n => n.ToDisplayString()).ToImmutableArray();
                var types = targets.OfType<INamedTypeSymbol>().ToImmutableArray();
                var members = targets.Where(t => !(t is INamedTypeSymbol) && !(t is INamespaceSymbol)).ToImmutableArray();
                return (symbol, _, _, _) => Matches(symbol, namespaces, types, members, arguments, null);
            }

            internal override VariableTest BindVariables(Binding binding)
            {
                var targets = binding.Resolve(_reference);
                if (targets.IsEmpty || !TypeArguments.TryResolve(binding, _arguments, out var arguments))
                {
                    return (_, _) => false;
                }

                var namespaces = targets.OfType<INamespaceSymbol>().Select(n => n.ToDisplayString()).ToImmutableArray();
                var types = targets.OfType<INamedTypeSymbol>().ToImmutableArray();
                var members = targets.Where(t => !(t is INamedTypeSymbol) && !(t is INamespaceSymbol)).ToImmutableArray();
                return (symbol, values) => Matches(symbol, namespaces, types, members, arguments, values);
            }

            /// <summary>
            /// A type matches itself and its constructions, which share its name. A member matches
            /// itself, its overrides and, for an interface member, its implementations, which share
            /// its name too. An explicit implementation is only reached through the interface.
            /// </summary>
            internal override Candidates CandidatesIn(Binding binding)
            {
                var targets = binding.Resolve(_reference);
                var types = targets.OfType<INamedTypeSymbol>().ToList();
                var members = targets.Where(t => !(t is INamedTypeSymbol)).ToList();
                return new Candidates(
                    new HashSet<string>(types.Select(t => t.Name)),
                    new HashSet<string>(members.Select(m => m.Name)),
                    new HashSet<string>(members.OfType<IMethodSymbol>().Where(m => m.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor).Select(m => m.ContainingType.Name)),
                    inferredTypes: types.Any(t => !t.IsStatic),
                    builders: members.Any(IsBuilder),
                    (types.Count > 0 ? SymbolKindsOf.AnyType : SymbolKinds.None) | members.Aggregate(SymbolKinds.None, (kinds, m) => kinds | SymbolKindsOf.Symbol(m)));
            }

            /// <param name="arguments">The type arguments written after the name; a member then matches only as a generic method constructed with them.</param>
            /// <param name="values">The types the arguments' type variables are bound to; null treats each as '_'.</param>
            private static bool Matches(ISymbol symbol, ImmutableArray<string> namespaces, ImmutableArray<INamedTypeSymbol> types, ImmutableArray<ISymbol> members, TypeArguments? arguments, TypeValues? values)
            {
                switch (symbol)
                {
                    case INamespaceSymbol ns:
                        // Namespaces from different assemblies are different symbols with one name.
                        return !namespaces.IsEmpty && namespaces.Contains(ns.ToDisplayString());
                    case ITypeSymbol type:
                        foreach (var target in types)
                        {
                            if (IsConstruction(type, target, arguments, values))
                            {
                                return true;
                            }
                        }

                        return false;
                    default:
                        if (arguments != null && !(symbol is IMethodSymbol method && arguments.Match(method.TypeArguments, values)))
                        {
                            return false;
                        }

                        foreach (var target in members)
                        {
                            if (IsOverrideOrImplementation(symbol, target))
                            {
                                return true;
                            }
                        }

                        return false;
                }
            }

            /// <summary>Whether a member is the target, overrides it, or implements it when it is an interface member.</summary>
            private static bool IsOverrideOrImplementation(ISymbol symbol, ISymbol target)
            {
                if (symbol is IMethodSymbol { ReducedFrom: { } unreduced })
                {
                    symbol = unreduced;
                }

                // Overrides and implicit implementations share the target's name; only an explicit implementation has another.
                if (symbol.Name != target.Name && !IsExplicitImplementation(symbol))
                {
                    return false;
                }

                var @interface = target.ContainingType is { TypeKind: TypeKind.Interface } containing && !target.IsStatic ? containing : null;
                for (var current = symbol; current != null; current = Overridden(current))
                {
                    if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, target)
                        || (@interface != null && Implements(current.OriginalDefinition, target, @interface)))
                    {
                        return true;
                    }
                }

                return false;
            }

            /// <summary>
            /// Whether <paramref name="member"/>, a definition, implements <paramref name="target"/>
            /// for its type, implicitly or explicitly. A member of a derived interface that
            /// implements it by a default body counts too.
            /// </summary>
            private static bool Implements(ISymbol member, ISymbol target, INamedTypeSymbol @interface)
            {
                if (member.ContainingType is not { } type || SymbolEqualityComparer.Default.Equals(type, @interface))
                {
                    return false;
                }

                foreach (var implemented in type.AllInterfaces)
                {
                    if (!SymbolEqualityComparer.Default.Equals(implemented.OriginalDefinition, @interface))
                    {
                        continue;
                    }

                    foreach (var candidate in implemented.GetMembers(target.Name))
                    {
                        if (SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, target)
                            && type.FindImplementationForInterfaceMember(candidate) is { } implementation
                            && SymbolEqualityComparer.Default.Equals(implementation.OriginalDefinition, member))
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            private static bool IsExplicitImplementation(ISymbol symbol) => symbol switch
            {
                IMethodSymbol method => !method.ExplicitInterfaceImplementations.IsEmpty,
                IPropertySymbol property => !property.ExplicitInterfaceImplementations.IsEmpty,
                IEventSymbol @event => !@event.ExplicitInterfaceImplementations.IsEmpty,
                _ => false,
            };

            private static ISymbol? Overridden(ISymbol symbol) => symbol switch
            {
                IMethodSymbol method => method.OverriddenMethod,
                IPropertySymbol property => property.OverriddenProperty,
                IEventSymbol @event => @event.OverriddenEvent,
                _ => null,
            };
        }

        /// <summary>Whether a glob, as for <see cref="Glob"/>, matches a namespace, type or member that <paramref name="assembly"/> declares.</summary>
        internal static bool GlobMatchesAny(string[] parts, IAssemblySymbol assembly) => new GlobPredicate(parts).MatchesAny(assembly.GlobalNamespace, 0);

        private sealed class GlobPredicate : SymbolPredicate
        {
            private readonly (string Name, int Arity)[] _parts;

            /// <remarks>
            /// A part without a generic suffix matches its name at any arity, so a part whose
            /// arity is <c>*</c>, from a `provides X&lt;..&gt;.**` line, is read as one without.
            /// </remarks>
            public GlobPredicate(string[] parts) =>
                _parts = parts.Select(p => p == "*" || p == "**" ? (p, -1)
                    : SymbolResolver.SplitArity(p) is (var name, SymbolResolver.AnyArity) ? (name, 0)
                    : SymbolResolver.SplitArity(p)).ToArray();

            internal override SymbolTest Bind(Binding binding)
            {
                if (!CanMatch(binding.Compilation))
                {
                    return (_, _, _, _) => false;
                }

                return (symbol, _, _, _) => IsMatch(symbol);
            }

            /// <summary>
            /// A glob whose last part is a name matches symbols of that name, or the constructors
            /// of a type of that name. One that ends in a wildcard matches the symbols it finds in
            /// the compilation, as <see cref="Matching"/> walks to them, or any name when there are
            /// too many to look at. One whose leading names lead to no namespace or type in the
            /// compilation matches nothing.
            /// </summary>
            internal override Candidates CandidatesIn(Binding binding)
            {
                if (!CanMatch(binding.Compilation))
                {
                    return Candidates.None;
                }

                var (last, _) = _parts[_parts.Length - 1];
                if (last == "*" || last == "**")
                {
                    if (Matching(binding.Compilation) is not { } matching)
                    {
                        return Candidates.OfKinds(QualifiedKinds);
                    }

                    var types = matching.OfType<INamedTypeSymbol>().ToList();
                    var members = matching.Where(m => !(m is INamedTypeSymbol)).ToList();
                    var constructors = members.OfType<IMethodSymbol>().Where(m => m.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor).ToList();
                    return new Candidates(
                        new HashSet<string>(types.Select(t => t.Name)),
                        new HashSet<string>(members.Select(MemberName)),
                        new HashSet<string>(constructors.Select(c => c.ContainingType.Name)),
                        inferredTypes: types.Any(t => !t.IsStatic),
                        builders: members.Any(IsBuilder),
                        matching.Count == 0 ? SymbolKinds.None : QualifiedKinds);
                }

                return Candidates.Of(new[] { last }, new[] { last, Candidates.Constructor }, new[] { last }, inferredTypes: true, builders: true, QualifiedKinds);
            }

            /// <summary>The most namespaces, types and members <see cref="Matching"/> looks at.</summary>
            private const int MatchingLimit = 10000;

            /// <summary>
            /// The namespaces, types and members of the compilation that the glob matches; null
            /// when finding them means looking at more than <see cref="MatchingLimit"/>. The walk
            /// follows the glob's leading names, and goes no deeper than its parts reach.
            /// </summary>
            private List<ISymbol>? Matching(Compilation compilation)
            {
                var matching = new List<ISymbol>();
                var deep = _parts.Any(p => p.Name == "**");
                var budget = MatchingLimit;
                return Collect(compilation.GlobalNamespace, 0) ? matching : null;

                // A container whose fully qualified name has depth segments; false when over budget.
                bool Collect(INamespaceOrTypeSymbol container, int depth)
                {
                    var leading = LeadingName(depth);
                    foreach (var member in container.GetMembers())
                    {
                        if (member is INamespaceOrTypeSymbol inner && leading != null && inner.Name != leading)
                        {
                            continue;
                        }

                        if (--budget < 0)
                        {
                            return false;
                        }

                        if (IsMatch(member))
                        {
                            matching.Add(member);
                        }

                        if (member is INamespaceOrTypeSymbol next && (deep || depth + 1 < _parts.Length) && !Collect(next, depth + 1))
                        {
                            return false;
                        }
                    }

                    return true;
                }
            }

            /// <summary>The name a member of a container at <paramref name="depth"/> must have, as the glob's leading names say; null from the first wildcard on.</summary>
            private string? LeadingName(int depth) =>
                depth < _parts.Length && _parts.Take(depth + 1).All(p => p.Name != "*" && p.Name != "**") ? _parts[depth].Name : null;

            /// <summary>The name source gives a member: `.ctor` for a constructor, an explicit implementation's interface member's name.</summary>
            private static string MemberName(ISymbol member) => member switch
            {
                IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } => Candidates.Constructor,
                IMethodSymbol { ExplicitInterfaceImplementations: { Length: > 0 } implemented } => implemented[0].Name,
                IPropertySymbol { ExplicitInterfaceImplementations: { Length: > 0 } implemented } => implemented[0].Name,
                IEventSymbol { ExplicitInterfaceImplementations: { Length: > 0 } implemented } => implemented[0].Name,
                _ => member.Name,
            };

            /// <summary>
            /// Whether the namespaces the glob's leading names spell are in the compilation. The
            /// walk stops at the first wildcard, or at a type, whose members a glob names in
            /// ways GetMembers doesn't, such as a constructor by its type's name.
            /// </summary>
            /// <summary>The kinds of symbol with a fully qualified name: namespaces, types and members.</summary>
            private const SymbolKinds QualifiedKinds = SymbolKinds.Namespace | SymbolKinds.NamedTypes | SymbolKinds.Members | SymbolKinds.Other;

            private bool CanMatch(Compilation compilation)
            {
                var current = compilation.GlobalNamespace;
                foreach (var (name, arity) in _parts)
                {
                    if (name == "*" || name == "**")
                    {
                        return true;
                    }

                    var next = current.GetMembers(name).Where(m => arity == 0 || m is INamedTypeSymbol { Arity: var a } && a == arity).ToList();
                    if (next.Count == 0)
                    {
                        return false;
                    }

                    // A namespace may share its name with a type; keep walking only through one namespace.
                    if (next.Count > 1 || !(next[0] is INamespaceSymbol ns))
                    {
                        return true;
                    }

                    current = ns;
                }

                return true;
            }

            /// <summary>
            /// Whether the glob matches a symbol inside <paramref name="container"/>, whose own name
            /// has <paramref name="depth"/> segments. Namespaces and types that the glob's leading
            /// names rule out are skipped.
            /// </summary>
            public bool MatchesAny(INamespaceOrTypeSymbol container, int depth)
            {
                var leading = LeadingName(depth);
                return container.GetMembers().Any(member =>
                    member is INamespaceOrTypeSymbol inner
                        ? (leading == null || inner.Name == leading) && (IsMatch(inner) || MatchesAny(inner, depth + 1))
                        : IsMatch(member));
            }

            /// <summary>
            /// Whether the glob matches the symbol's fully qualified name. The parts after the last
            /// `**` match from the symbol outwards, without building the name, which a glob with no
            /// `**` never needs.
            /// </summary>
            private bool IsMatch(ISymbol symbol)
            {
                var current = symbol;
                var part = _parts.Length - 1;
                for (; part >= 0 && _parts[part].Name != "**"; part--)
                {
                    if (current == null || current is INamespaceSymbol { IsGlobalNamespace: true } || !(Segment(current) is { } segment))
                    {
                        return false;
                    }

                    var (name, arity) = segment;
                    var (pattern, patternArity) = _parts[part];
                    if (pattern != "*" && (pattern != name || (patternArity != 0 && patternArity != arity)))
                    {
                        return false;
                    }

                    current = current.ContainingSymbol;
                }

                if (part < 0)
                {
                    return current is INamespaceSymbol { IsGlobalNamespace: true };
                }

                return QualifiedName(symbol) is { } qualified && Matches(0, qualified, 0);
            }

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
            private readonly string[] _pattern;

            public ParametersPredicate(string[] pattern) => _pattern = pattern;

            internal override SymbolTest Bind(Binding binding)
            {
                // Null for '..'.
                var pattern = _pattern
                    .Select(t => t == AnyParameters ? null : TypeTest.Resolve(binding, t))
                    .ToArray();
                var runs = pattern.Select(t => t == null).ToArray();
                return (symbol, _, _, _) => Signature(symbol) is { } signature && Runs.Match(runs, signature.Length, new Entries(pattern, signature, null));
            }

            /// <summary>
            /// Whether some construction of <paramref name="symbol"/>, a member as declared, could
            /// match each of <paramref name="lists"/>. A parameter whose declared type is a type
            /// parameter matches any entry, and one whose type holds a type parameter, as
            /// `IEnumerable&lt;T&gt;`, matches an entry that names its generic type. An entry with a
            /// scanning typeset or a type variable matches any one parameter, since only analysis
            /// knows its types.
            /// </summary>
            internal static bool CanMatch(Binding binding, ISymbol symbol, IEnumerable<string[]> lists)
            {
                if (Signature(symbol) is not { } signature)
                {
                    return false;
                }

                foreach (var list in lists)
                {
                    var entries = list.Select(t => t == AnyParameters ? null : KnownOnlyAtAnalysis(t) ? TypeArguments.Any : t).ToArray();
                    var pattern = entries.Select(t => t == null ? null : TypeTest.Resolve(binding, t)).ToArray();
                    var runs = pattern.Select(t => t == null).ToArray();
                    var definitions = entries
                        .Select(t => t == null ? new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default) : new HashSet<ITypeSymbol>(
                            TypeTest.Names(t).SelectMany(name => binding.Resolve(name)).OfType<ITypeSymbol>().Select(type => type.OriginalDefinition),
                            SymbolEqualityComparer.Default))
                        .ToArray();
                    bool Constructible(int part, ITypeSymbol declared) => declared switch
                    {
                        ITypeParameterSymbol => true,
                        INamedTypeSymbol generic when HoldsTypeParameter(declared) => definitions[part].Contains(generic.OriginalDefinition),
                        IArrayTypeSymbol or IPointerTypeSymbol => HoldsTypeParameter(declared),
                        _ => false,
                    };

                    if (!Runs.Match(runs, signature.Length, new Entries(pattern, signature, Constructible)))
                    {
                        return false;
                    }
                }

                return true;
            }

            private static bool KnownOnlyAtAnalysis(string test) => test.Contains(TypeTest.TypesetPrefix) || test.Contains("$");

            private static bool HoldsTypeParameter(ITypeSymbol type) => type switch
            {
                ITypeParameterSymbol => true,
                IArrayTypeSymbol array => HoldsTypeParameter(array.ElementType),
                IPointerTypeSymbol pointer => HoldsTypeParameter(pointer.PointedAtType),
                INamedTypeSymbol named => named.TypeArguments.Any(HoldsTypeParameter),
                _ => false,
            };

            /// <summary>Each parameter's type as used and as declared; null for a symbol without a parameter list.</summary>
            /// <summary>Methods, constructors and indexers have parameters; types don't.</summary>
            internal override Candidates CandidatesIn(Binding binding)
            {
                return new Candidates(types: new HashSet<string>(), members: null, constructed: null, inferredTypes: false, builders: true,
                    SymbolKinds.Method | SymbolKinds.Constructor | SymbolKinds.LocalFunction | SymbolKinds.Other | SymbolKinds.Property);
            }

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

            /// <summary>
            /// A signature's parameters against the entries: a parameter matches by its type as
            /// used or as declared.
            /// </summary>
            private readonly struct Entries : IRunEntries
            {
                private readonly TypeTest?[] _tests;
                private readonly (ITypeSymbol Used, ITypeSymbol Declared)[] _signature;
                private readonly Func<int, ITypeSymbol, bool>? _constructible;

                /// <param name="constructible">Whether entry N could match a construction of a declared type; null to match types as they are.</param>
                public Entries(TypeTest?[] tests, (ITypeSymbol Used, ITypeSymbol Declared)[] signature, Func<int, ITypeSymbol, bool>? constructible)
                {
                    _tests = tests;
                    _signature = signature;
                    _constructible = constructible;
                }

                public bool Matches(int part, int at) =>
                    _tests[part] is { } test
                    && (test.Matches(_signature[at].Used) || test.Matches(_signature[at].Declared) || _constructible?.Invoke(part, _signature[at].Declared) == true);

                public void Undo(int part, int at)
                {
                }

                public bool Found() => true;
            }
        }

        private sealed class AttributePredicate : SymbolPredicate
        {
            private readonly SymbolPredicate _type;

            public AttributePredicate(SymbolPredicate type) => _type = type;

            internal override bool CallsCustom => _type.CallsCustom;

            internal override SymbolTest Bind(Binding binding)
            {
                if (_type.CandidatesIn(binding).IsNone)
                {
                    return (_, _, _, _) => false;
                }

                var type = _type.Bind(binding);
                return (symbol, _, _, _) => symbol.GetAttributes().Any(a => a.AttributeClass is { } attribute && type(attribute, attribute.ContainingSymbol, null, null));
            }

            internal override Candidates CandidatesIn(Binding binding) =>
                _type.CandidatesIn(binding).IsNone ? Candidates.None : Candidates.Any;
        }

        private sealed class AttributeTypePredicate : SymbolPredicate
        {
            private readonly string _reference;

            public AttributeTypePredicate(string reference) => _reference = reference;

            internal override SymbolTest Bind(Binding binding)
            {
                var types = SymbolResolver.ResolveAttribute(binding.Compilation, _reference);
                return (symbol, _, _, _) => symbol is INamedTypeSymbol type && types.Any(t => SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, t));
            }

            internal override Candidates CandidatesIn(Binding binding)
            {
                var types = SymbolResolver.ResolveAttribute(binding.Compilation, _reference);
                return types.IsEmpty
                    ? Candidates.None
                    : new Candidates(new HashSet<string>(types.Select(t => t.Name)), new HashSet<string>(), new HashSet<string>(), inferredTypes: true, builders: false, SymbolKindsOf.AnyType);
            }
        }
    }
}
