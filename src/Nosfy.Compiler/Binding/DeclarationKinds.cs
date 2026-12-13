using System;
using System.Collections.Generic;
using System.Linq;

namespace Nosfy.Compiler.Binding
{
    /// <summary>The kinds of declaration a condition can match, as far as the compiler can tell.</summary>
    [Flags]
    internal enum DeclarationKinds
    {
        None = 0,
        Namespace = 1 << 0,
        Class = 1 << 1,
        Struct = 1 << 2,
        Interface = 1 << 3,
        Enum = 1 << 4,
        Delegate = 1 << 5,
        Method = 1 << 6,
        Constructor = 1 << 7,
        Property = 1 << 8,
        Field = 1 << 9,
        Event = 1 << 10,
        Parameter = 1 << 11,
        TypeParameter = 1 << 12,
        LocalFunction = 1 << 13,
        Local = 1 << 14,

        Type = Class | Struct | Interface | Enum | Delegate,
        Member = Method | Constructor | Property | Field | Event,
        All = (1 << 15) - 1,
    }

    /// <summary>
    /// Which declarations an effect's conditions can match, from kind keywords, `base`,
    /// parameter lists and selectors, and which kinds can spell a modifier.
    /// </summary>
    internal static class DeclarationKindsOf
    {
        private static readonly (DeclarationKinds Kind, string Name)[] Names =
        {
            (DeclarationKinds.Namespace, "namespaces"),
            (DeclarationKinds.Class, "classes"),
            (DeclarationKinds.Struct, "structs"),
            (DeclarationKinds.Interface, "interfaces"),
            (DeclarationKinds.Enum, "enums"),
            (DeclarationKinds.Delegate, "delegates"),
            (DeclarationKinds.Method, "methods"),
            (DeclarationKinds.Constructor, "constructors"),
            (DeclarationKinds.Property, "properties"),
            (DeclarationKinds.Field, "fields"),
            (DeclarationKinds.Event, "events"),
            (DeclarationKinds.Parameter, "parameters"),
            (DeclarationKinds.TypeParameter, "type parameters"),
            (DeclarationKinds.LocalFunction, "local functions"),
            (DeclarationKinds.Local, "locals"),
        };

        /// <summary>The kinds `return=` tests: what returns a value.</summary>
        public const DeclarationKinds Returning = DeclarationKinds.Method | DeclarationKinds.Delegate | DeclarationKinds.LocalFunction;

        /// <summary>The kinds `type=` tests: what holds a value.</summary>
        public const DeclarationKinds Holding = DeclarationKinds.Property | DeclarationKinds.Field | DeclarationKinds.Event | DeclarationKinds.Parameter | DeclarationKinds.Local;

        /// <param name="selector">A selector's condition by name; null when it has errors.</param>
        public static DeclarationKinds Of(BoundPredicate predicate, Func<string, BoundPredicate?> selector) =>
            Of(predicate, selector, new HashSet<string>());

        private static DeclarationKinds Of(BoundPredicate predicate, Func<string, BoundPredicate?> selector, HashSet<string> seen) => predicate switch
        {
            BoundAndPredicate and => and.Operands.Aggregate(DeclarationKinds.All, (kinds, o) => kinds & Of(o, selector, seen)),
            BoundOrPredicate or => or.Operands.Aggregate(DeclarationKinds.None, (kinds, o) => kinds | Of(o, selector, seen)),
            BoundKeywordPredicate keyword => OfKeyword(keyword.Keyword),
            BoundSelectorPredicate reference => seen.Add(reference.Name) && selector(reference.Name) is { } condition
                ? Of(condition, selector, seen)
                : DeclarationKinds.All,

            // Only a type other than an interface has a base class, and only a type implements.
            BoundRelationPredicate { Relation: BoundRelation.Base } => DeclarationKinds.Type | DeclarationKinds.TypeParameter,
            BoundRelationPredicate { Relation: BoundRelation.Returns } => Returning,
            BoundRelationPredicate { Relation: BoundRelation.ValueType } => Holding,
            BoundParametersPredicate => DeclarationKinds.Method | DeclarationKinds.Constructor | DeclarationKinds.Property | DeclarationKinds.Delegate | DeclarationKinds.LocalFunction,
            BoundAttributePredicate => DeclarationKinds.All & ~DeclarationKinds.Namespace,

            // `not`, `in`, names, patterns and the rest say nothing certain about the kind.
            _ => DeclarationKinds.All,
        };

        private static DeclarationKinds OfKeyword(string keyword) => keyword switch
        {
            "namespace" => DeclarationKinds.Namespace,
            "type" => DeclarationKinds.Type,
            "class" => DeclarationKinds.Class,
            "struct" => DeclarationKinds.Struct,
            "interface" => DeclarationKinds.Interface,
            "record" => DeclarationKinds.Class | DeclarationKinds.Struct,
            "enum" => DeclarationKinds.Enum,
            "delegate" => DeclarationKinds.Delegate,
            "nested" => DeclarationKinds.Type,
            "member" => DeclarationKinds.Member,
            "method" => DeclarationKinds.Method,
            "constructor" => DeclarationKinds.Constructor,
            "property" => DeclarationKinds.Property,
            "field" => DeclarationKinds.Field,
            "event" => DeclarationKinds.Event,
            "parameter" => DeclarationKinds.Parameter,
            "type_parameter" => DeclarationKinds.TypeParameter,
            "local_function" => DeclarationKinds.LocalFunction,
            "local" => DeclarationKinds.Local,
            _ => DeclarationKinds.All,
        };

        /// <summary>The kinds of declaration that C# lets spell the modifier.</summary>
        public static DeclarationKinds Spelling(string keyword) => keyword switch
        {
            "sealed" or "abstract" => DeclarationKinds.Class | DeclarationKinds.Method | DeclarationKinds.Property | DeclarationKinds.Event,
            "virtual" or "override" => DeclarationKinds.Method | DeclarationKinds.Property | DeclarationKinds.Event,
            "static" => DeclarationKinds.Class | DeclarationKinds.Member | DeclarationKinds.LocalFunction,
            "async" => DeclarationKinds.Method | DeclarationKinds.LocalFunction,
            "readonly" => DeclarationKinds.Struct | DeclarationKinds.Method | DeclarationKinds.Property | DeclarationKinds.Field,
            "partial" => DeclarationKinds.Class | DeclarationKinds.Struct | DeclarationKinds.Interface | DeclarationKinds.Method,
            "const" => DeclarationKinds.Field | DeclarationKinds.Local,
            _ => DeclarationKinds.Type | DeclarationKinds.Member,
        };

        /// <summary>The kinds as a list, as in "namespaces, enums and delegates".</summary>
        public static string Describe(DeclarationKinds kinds)
        {
            var names = Names.Where(n => (kinds & n.Kind) != 0).Select(n => n.Name).ToList();
            return names.Count switch
            {
                0 => "nothing",
                1 => names[0],
                _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1],
            };
        }
    }
}
