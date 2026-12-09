using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
{
    /// <summary>
    /// What a bound test can match, as far as names tell, worked out once per compilation so the
    /// analyzer can skip what can't match before it asks the semantic model. It errs towards more:
    /// a symbol it leaves out never matches, while one it lets in may still fail the test.
    /// </summary>
    /// <remarks>
    /// A null set stands for any name. <see cref="Members"/> holds the names of matching symbols
    /// that aren't types, namespaces among them; a constructor's name is ".ctor", and
    /// <see cref="Constructed"/> holds the names of the types whose constructors match, since
    /// source names a constructor by its type's name.
    /// </remarks>
    internal sealed class Candidates
    {
        public const string Constructor = ".ctor";

        /// <summary>The name C# gives an indexer.</summary>
        public const string Indexer = "this[]";

        public static readonly Candidates Any = new Candidates(null, null, null, inferredTypes: true, builders: true);

        public static readonly Candidates None = new Candidates(Empty(), Empty(), Empty(), inferredTypes: false, builders: false, SymbolKinds.None);

        public Candidates(HashSet<string>? types, HashSet<string>? members, HashSet<string>? constructed, bool inferredTypes, bool builders, SymbolKinds kinds = SymbolKinds.All)
        {
            Types = types;
            Members = members;
            Constructed = constructed;
            InferredTypes = inferredTypes;
            Builders = builders;
            Kinds = kinds;
            if (types != null && members != null && constructed != null)
            {
                _spellings = new HashSet<string>(types.Concat(members).Concat(constructed));
                foreach (var name in types.Concat(constructed))
                {
                    if (name.EndsWith("Attribute", StringComparison.Ordinal))
                    {
                        _spellings.Add(name.Substring(0, name.Length - "Attribute".Length));
                    }
                }
            }
        }

        /// <summary>The spellings of a simple name that can bind to a match; null for any.</summary>
        private readonly HashSet<string>? _spellings;

        /// <summary>Any name, of these kinds of symbol.</summary>
        public static Candidates OfKinds(SymbolKinds kinds) => new Candidates(null, null, null, inferredTypes: true, builders: true, kinds);

        /// <summary>The names of matching types; null for any.</summary>
        public HashSet<string>? Types { get; }

        /// <summary>The names of matching symbols that aren't types; null for any.</summary>
        public HashSet<string>? Members { get; }

        /// <summary>The names of types whose constructors match; null for any.</summary>
        public HashSet<string>? Constructed { get; }

        /// <summary>
        /// Whether a matching type can be one the code doesn't name: the type `var`, `new()` or a
        /// generic method's inferred type arguments stand for. A static class can't be.
        /// </summary>
        public bool InferredTypes { get; }

        /// <summary>
        /// Whether a matching method can be a collection builder's, which a collection expression
        /// calls whatever its name: a static method whose last parameter is a ReadOnlySpan.
        /// </summary>
        public bool Builders { get; }

        /// <summary>The kinds of symbol that can match.</summary>
        public SymbolKinds Kinds { get; }

        /// <summary>Whether nothing can match.</summary>
        public bool IsNone => (Types is { Count: 0 } && Members is { Count: 0 }) || Kinds == SymbolKinds.None;

        /// <summary>Whether a symbol that isn't a type, with one of <paramref name="names"/>, can match.</summary>
        public bool MayMatchMember(IEnumerable<string> names) => Members == null || names.Any(Members.Contains);

        /// <summary>Whether a user-defined operator or conversion can match.</summary>
        public bool MayMatchOperator => Members == null || Members.Any(name => name.StartsWith("op_", System.StringComparison.Ordinal));

        /// <summary>
        /// Whether a simple name spelled <paramref name="text"/> can bind to a match, directly: a
        /// type or member of that name, a constructor through its type's name, or an attribute
        /// class through its name without the "Attribute" suffix.
        /// </summary>
        public bool MayBeSpelled(string text) => _spellings == null || _spellings.Contains(text);

        public static Candidates Of(IEnumerable<string> types, IEnumerable<string> members, IEnumerable<string> constructed, bool inferredTypes, bool builders, SymbolKinds kinds) =>
            new Candidates(new HashSet<string>(types), new HashSet<string>(members), new HashSet<string>(constructed), inferredTypes, builders, kinds);

        public static Candidates Union(IEnumerable<Candidates> all)
        {
            var list = all.ToList();
            return new Candidates(
                Union(list.Select(c => c.Types)),
                Union(list.Select(c => c.Members)),
                Union(list.Select(c => c.Constructed)),
                list.Any(c => c.InferredTypes),
                list.Any(c => c.Builders),
                list.Aggregate(SymbolKinds.None, (kinds, c) => kinds | c.Kinds));
        }

        public static Candidates Intersection(IEnumerable<Candidates> all)
        {
            var list = all.ToList();
            if (list.Count == 0)
            {
                return Any;
            }

            return new Candidates(
                Intersection(list.Select(c => c.Types)),
                Intersection(list.Select(c => c.Members)),
                Intersection(list.Select(c => c.Constructed)),
                list.All(c => c.InferredTypes),
                list.All(c => c.Builders),
                list.Aggregate(SymbolKinds.All, (kinds, c) => kinds & c.Kinds));
        }

        private static HashSet<string> Empty() => new HashSet<string>();

        private static HashSet<string>? Union(IEnumerable<HashSet<string>?> sets)
        {
            var result = Empty();
            foreach (var set in sets)
            {
                if (set == null)
                {
                    return null;
                }

                result.UnionWith(set);
            }

            return result;
        }

        private static HashSet<string>? Intersection(IEnumerable<HashSet<string>?> sets)
        {
            HashSet<string>? result = null;
            foreach (var set in sets)
            {
                if (set == null)
                {
                    continue;
                }

                if (result == null)
                {
                    result = new HashSet<string>(set);
                }
                else
                {
                    result.IntersectWith(set);
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Kinds of symbol, as finely as rules tell them apart: a set of them says what a test can
    /// match, and what a declaration's syntax can declare.
    /// </summary>
    [Flags]
    internal enum SymbolKinds
    {
        None = 0,
        Namespace = 1 << 0,
        Class = 1 << 1,
        Struct = 1 << 2,
        Interface = 1 << 3,
        Enum = 1 << 4,
        Delegate = 1 << 5,
        TypeParameter = 1 << 6,

        /// <summary>A method as `method` means it: not a constructor, accessor, local function or lambda.</summary>
        Method = 1 << 7,
        Constructor = 1 << 8,
        Property = 1 << 9,
        Field = 1 << 10,
        ConstField = 1 << 11,
        Event = 1 << 12,
        Parameter = 1 << 13,
        Local = 1 << 14,
        ConstLocal = 1 << 15,
        LocalFunction = 1 << 16,

        /// <summary>Everything else: accessors, lambdas, range variables, labels, arrays, pointers.</summary>
        Other = 1 << 17,

        NamedTypes = Class | Struct | Interface | Enum | Delegate,
        Fields = Field | ConstField,
        Locals = Local | ConstLocal,
        Members = Method | Constructor | Property | Fields | Event,
        All = (1 << 18) - 1,
    }

    internal static class SymbolKindsOf
    {
        public static SymbolKinds Symbol(ISymbol symbol) => symbol switch
        {
            INamespaceSymbol => SymbolKinds.Namespace,
            INamedTypeSymbol type => type.TypeKind switch
            {
                TypeKind.Class => SymbolKinds.Class,
                TypeKind.Struct => SymbolKinds.Struct,
                TypeKind.Interface => SymbolKinds.Interface,
                TypeKind.Enum => SymbolKinds.Enum,
                TypeKind.Delegate => SymbolKinds.Delegate,
                _ => SymbolKinds.Other,
            },
            ITypeParameterSymbol => SymbolKinds.TypeParameter,
            IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } => SymbolKinds.Constructor,
            IMethodSymbol { MethodKind: MethodKind.LocalFunction } => SymbolKinds.LocalFunction,
            IMethodSymbol { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove
                or MethodKind.EventRaise or MethodKind.AnonymousFunction or MethodKind.FunctionPointerSignature } => SymbolKinds.Other,
            IMethodSymbol => SymbolKinds.Method,
            IPropertySymbol => SymbolKinds.Property,
            IFieldSymbol { IsConst: true } => SymbolKinds.ConstField,
            IFieldSymbol => SymbolKinds.Field,
            IEventSymbol => SymbolKinds.Event,
            IParameterSymbol => SymbolKinds.Parameter,
            ILocalSymbol { IsConst: true } => SymbolKinds.ConstLocal,
            ILocalSymbol => SymbolKinds.Local,
            _ => SymbolKinds.Other,
        };

        /// <summary>What a type matches through IsOrInherits: types of any kind, and type parameters.</summary>
        public const SymbolKinds AnyType = SymbolKinds.NamedTypes | SymbolKinds.TypeParameter | SymbolKinds.Other;

        /// <summary>The kinds a symbol keyword (`class`, `local`, `const`) matches; All for one that tests something else.</summary>
        public static SymbolKinds Keyword(string keyword) => keyword switch
        {
            "namespace" => SymbolKinds.Namespace,
            "type" or "nested" => SymbolKinds.NamedTypes | SymbolKinds.Other,
            "class" => SymbolKinds.Class,
            "struct" => SymbolKinds.Struct,
            "interface" => SymbolKinds.Interface,
            "record" => SymbolKinds.Class | SymbolKinds.Struct,
            "enum" => SymbolKinds.Enum,
            "delegate" => SymbolKinds.Delegate,
            "member" => SymbolKinds.Members,
            "method" => SymbolKinds.Method,
            "constructor" => SymbolKinds.Constructor,
            "property" => SymbolKinds.Property,
            "field" => SymbolKinds.Fields,
            "event" => SymbolKinds.Event,
            "parameter" => SymbolKinds.Parameter,
            "type_parameter" => SymbolKinds.TypeParameter,
            "local_function" => SymbolKinds.LocalFunction,
            "local" => SymbolKinds.Locals,
            "const" => SymbolKinds.ConstField | SymbolKinds.ConstLocal,
            "async" => SymbolKinds.Method | SymbolKinds.LocalFunction | SymbolKinds.Other,
            _ => SymbolKinds.All,
        };
    }
}
