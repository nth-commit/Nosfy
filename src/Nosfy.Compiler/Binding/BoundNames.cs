using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;

namespace Nosfy.Compiler.Binding
{
    /// <summary>What a name in a condition must resolve to. The members match Nosfy.Engine.ProvidedNameKind's.</summary>
    public enum BoundNameKind
    {
        /// <summary>A namespace, type or member.</summary>
        Symbol,

        /// <summary>An attribute type, which may leave out the "Attribute" suffix.</summary>
        Attribute,

        /// <summary>A type, as in a parameter list.</summary>
        Type,

        /// <summary>A pattern with wildcards, which matches any number of symbols.</summary>
        Glob,

        /// <summary>A member's name with parameter lists, which one overload must match.</summary>
        Overload,
    }

    /// <summary>
    /// A name with the parameter lists one member must match: `System.String.Join(.., char, ..)`,
    /// or `is=` with `parameters=` beside it on a line.
    /// </summary>
    public sealed record BoundOverload(BoundSymbolPredicate Name, ImmutableArray<BoundParametersPredicate> Lists)
    {
        /// <summary>The lists in the engine's encoding, as Nosfy.Engine.Overloads takes them.</summary>
        public string[][] Encoded => Lists.Select(list => list.Pattern.Select(t => t?.Reference ?? "..").ToArray()).ToArray();

        /// <summary>The name and its lists as <paramref name="source"/> writes them: "Join(.., char)", or "Join with parameters=(char, ..) and parameters=(.., int)" for several.</summary>
        public string Written(SourceText source)
        {
            var lists = Lists.Select(list => "(" + string.Join(", ", list.Pattern.Select(t => t == null ? ".." : source.ToString(t.Span))) + ")").ToList();
            return lists.Count == 1
                ? source.ToString(Name.Span) + lists[0]
                : source.ToString(Name.Span) + " with " + string.Join(" and ", lists.Select(list => "parameters=" + list));
        }
    }

    /// <summary>A name or pattern a condition mentions.</summary>
    /// <param name="Reference">As for <see cref="BoundSymbolPredicate.Reference"/>.</param>
    public sealed record BoundName(string Reference, TextSpan Span, BoundNameKind Kind);

    /// <summary>Finds the names and patterns that conditions and effects mention.</summary>
    public static class BoundNames
    {
        /// <summary>Everything an effect tests, as one condition: an attribute effect's attribute joins its declaration's conditions.</summary>
        public static BoundPredicate Condition(BoundEffect effect) => effect switch
        {
            BoundForbidUse forbid => forbid.Target,
            BoundForbidConversion forbid => new BoundAndPredicate(ImmutableArray.Create(forbid.Target, forbid.Occurrence)),
            BoundForbidAttribute forbid => new BoundAndPredicate(ImmutableArray.Create<BoundPredicate>(new BoundAttributeTypePredicate(forbid.Attribute), forbid.Declaration)),
            BoundForbidModifier forbid => forbid.Declaration,
            BoundRequireModifier require => require.Declaration,
            BoundRequireAttribute require => new BoundAndPredicate(ImmutableArray.Create<BoundPredicate>(new BoundAttributeTypePredicate(require.Attribute), require.Declaration)),
            BoundForbidName forbid => forbid.Declaration,
            BoundRequireName require => require.Declaration,
            BoundForbidFile forbid => forbid.Declaration,
            BoundRequireFile require => require.Declaration,
            BoundRequireRelation require => new BoundAndPredicate(ImmutableArray.Create<BoundPredicate>(new BoundRelationPredicate(BoundRelation.Base, require.Type), require.Declaration)),
            BoundForbidValue forbid => forbid.Occurrence,
            BoundForbidNameof forbid => forbid.Target,
            BoundForbidStringContent forbid => forbid.Occurrence,
            BoundForbidBase forbid => new BoundAndPredicate(ImmutableArray.Create<BoundPredicate>(new BoundRelationPredicate(BoundRelation.Base, forbid.Type), forbid.Declaration)),
            BoundForbidMultiple multiple => multiple.KeyType is { } key ? new BoundAndPredicate(ImmutableArray.Create<BoundPredicate>(new BoundRelationPredicate(BoundRelation.Base, key), multiple.Declaration)) : multiple.Declaration,
            BoundCounterpart counterpart => new BoundAndPredicate(ImmutableArray.Create<BoundPredicate>(new BoundRelationPredicate(BoundRelation.Base, counterpart.Type), counterpart.Counterpart, counterpart.Owner)),
            BoundDeclaredType declared => new BoundAndPredicate(ImmutableArray.Create<BoundPredicate>(new BoundRelationPredicate(declared.Returns ? BoundRelation.Returns : BoundRelation.ValueType, declared.Type), declared.Declaration)),
        };

        /// <summary>
        /// A reference without its type arguments: "Contoso.IHandler`2" for
        /// "Contoso.IHandler`2[Contoso.Command,_]". The arguments' own names are checked on their own.
        /// </summary>
        public static string Definition(string reference)
        {
            var open = reference.IndexOf('[');
            return open < 0 ? reference : reference.Substring(0, open);
        }

        /// <summary>
        /// The names in a condition, each place once, not counting those inside the selectors it
        /// uses.
        /// </summary>
        public static IEnumerable<BoundName> In(BoundPredicate predicate) =>
            All(predicate).GroupBy(name => name.Span).Select(place => place.First());

        /// <summary>
        /// The names in a condition that go with parameter lists, each place once: a name and the
        /// lists that test the same symbol beside it.
        /// </summary>
        public static IEnumerable<BoundOverload> WithParameters(BoundPredicate predicate) =>
            Overloads(predicate).GroupBy(overload => overload.Name.Span).Select(place => place.First());

        private static IEnumerable<BoundOverload> Overloads(BoundPredicate predicate)
        {
            switch (predicate)
            {
                case BoundAndPredicate and:
                    // A union's cases match by pattern, not by OfType.
                    var lists = and.Operands.SelectMany(operand => operand is BoundParametersPredicate list ? new[] { list } : new BoundParametersPredicate[0]).ToImmutableArray();
                    var here = lists.IsEmpty
                        ? Enumerable.Empty<BoundOverload>()
                        : and.Operands.SelectMany(operand => operand is BoundSymbolPredicate name ? new[] { new BoundOverload(name, lists) } : new BoundOverload[0]);
                    return here.Concat(and.Operands.SelectMany(Overloads));
                case BoundOrPredicate or:
                    return or.Operands.SelectMany(Overloads);
                case BoundNotPredicate not:
                    return Overloads(not.Operand);
                case BoundRelationPredicate relation:
                    return Overloads(relation.Operand);
                case BoundDeclaredInPredicate declaredIn:
                    return Overloads(declaredIn.Operand);
                case BoundViaPredicate via:
                    return Overloads(via.Method);
                case BoundScanPredicate scan:
                    return scan.Lines.SelectMany(line => Overloads(line.Declaration));
                case BoundAttributePredicate attribute:
                    return Overloads(attribute.Type);
                case BoundInPredicate @in:
                    return Overloads(@in.Operand);
                default:
                    return Enumerable.Empty<BoundOverload>();
            }
        }

        /// <summary>The names in a condition that `any()` takes, as in `any(System.Threading.Tasks.Task)`.</summary>
        public static IEnumerable<BoundName> WithAny(BoundPredicate predicate) => predicate switch
        {
            BoundOrPredicate { Operands: { Length: 2 } operands } when IsAny(operands) => All(operands[0]),
            BoundOrPredicate or => or.Operands.SelectMany(WithAny),
            BoundAndPredicate and => and.Operands.SelectMany(WithAny),
            BoundNotPredicate not => WithAny(not.Operand),
            BoundRelationPredicate relation => WithAny(relation.Operand),
            BoundDeclaredInPredicate declaredIn => WithAny(declaredIn.Operand),
            BoundViaPredicate via => WithAny(via.Method),
            BoundScanPredicate scan => scan.Lines.SelectMany(line => WithAny(line.Declaration)),
            BoundAttributePredicate attribute => WithAny(attribute.Type),
            BoundInPredicate @in => WithAny(@in.Operand),
            _ => Enumerable.Empty<BoundName>(),
        };

        /// <summary>Whether two alternatives are what `any(X)` binds to: X, or a base matching X.</summary>
        private static bool IsAny(ImmutableArray<BoundPredicate> operands) =>
            operands[1] is BoundRelationPredicate { Relation: BoundRelation.Base } relation
            && All(operands[0]).Select(n => n.Span).SequenceEqual(All(relation.Operand).Select(n => n.Span));

        /// <summary>
        /// The names a `base=` or `base()` tests directly, as `System.Threading.Tasks.Task` in
        /// `base=System.Threading.Tasks.Task`: not those under `any()`, in a type argument or in a
        /// parameter list.
        /// </summary>
        public static IEnumerable<BoundName> UnderBase(BoundPredicate predicate) =>
            BaseSymbols(predicate, under: false).Select(symbol => new BoundName(Definition(symbol.Reference), symbol.Span, BoundNameKind.Symbol));

        /// <summary>The names <see cref="UnderBase"/> gives, with their type arguments, as `Contoso.IHandler`*[$T,..]`.</summary>
        public static IEnumerable<BoundSymbolPredicate> BaseSymbols(BoundPredicate predicate) => BaseSymbols(predicate, under: false);

        private static IEnumerable<BoundSymbolPredicate> BaseSymbols(BoundPredicate predicate, bool under) => predicate switch
        {
            BoundOrPredicate { Operands: { Length: 2 } operands } when IsAny(operands) => BaseSymbols(operands[0], under: false),
            BoundRelationPredicate { Relation: BoundRelation.Base } relation => BaseSymbols(relation.Operand, under: true),
            BoundRelationPredicate relation => BaseSymbols(relation.Operand, under: false),
            BoundOrPredicate or => or.Operands.SelectMany(operand => BaseSymbols(operand, under)),
            BoundAndPredicate and => and.Operands.SelectMany(operand => BaseSymbols(operand, under)),
            BoundNotPredicate not => BaseSymbols(not.Operand, under),
            BoundDeclaredInPredicate declaredIn => BaseSymbols(declaredIn.Operand, under: false),
            BoundViaPredicate via => BaseSymbols(via.Method, under: false),
            BoundScanPredicate scan => scan.Lines.SelectMany(line => BaseSymbols(line.Declaration, under: false)),
            BoundAttributePredicate attribute => BaseSymbols(attribute.Type, under: false),
            BoundInPredicate @in => BaseSymbols(@in.Operand, under: false),
            BoundSymbolPredicate symbol when under => new[] { symbol },
            _ => Enumerable.Empty<BoundSymbolPredicate>(),
        };

        /// <summary>The type names in a condition's parameter lists, which are exact types.</summary>
        public static IEnumerable<BoundName> InParameters(BoundPredicate predicate) => predicate switch
        {
            BoundParametersPredicate parameters => All(parameters),
            BoundOrPredicate or => or.Operands.SelectMany(InParameters),
            BoundAndPredicate and => and.Operands.SelectMany(InParameters),
            BoundNotPredicate not => InParameters(not.Operand),
            BoundRelationPredicate relation => InParameters(relation.Operand),
            BoundDeclaredInPredicate declaredIn => InParameters(declaredIn.Operand),
            BoundViaPredicate via => InParameters(via.Method),
            BoundScanPredicate scan => scan.Lines.SelectMany(line => InParameters(line.Declaration)),
            BoundAttributePredicate attribute => InParameters(attribute.Type),
            BoundInPredicate @in => InParameters(@in.Operand),
            _ => Enumerable.Empty<BoundName>(),
        };

        private static IEnumerable<BoundName> All(BoundPredicate predicate) => predicate switch
        {
            BoundSymbolPredicate symbol => symbol.Arguments.Insert(0, new BoundName(Definition(symbol.Reference), symbol.Span, BoundNameKind.Symbol)),
            BoundAttributePredicate attribute => All(attribute.Type),
            BoundAttributeTypePredicate attribute => new[] { new BoundName(attribute.Attribute.Reference, attribute.Attribute.Span, BoundNameKind.Attribute) },
            // A parameter's test lists its own names, each at its place: its reference may be a whole test, as in "System.Char|System.String".
            BoundParametersPredicate parameters => parameters.Pattern.OfType<BoundTypeName>().SelectMany(t => t.Arguments),
            BoundGlobPredicate glob => new[] { new BoundName(string.Join(".", glob.Parts), glob.Span, BoundNameKind.Glob) },
            BoundOrPredicate or => or.Operands.SelectMany(All),
            BoundAndPredicate and => and.Operands.SelectMany(All),
            BoundNotPredicate not => All(not.Operand),
            BoundKeywordPredicate or BoundSelectorPredicate or BoundCustomPredicate or BoundModifierPredicate or BoundNamePredicate or BoundFilePredicate or BoundExpressionPredicate => Enumerable.Empty<BoundName>(),
            BoundRelationPredicate relation => All(relation.Operand),
            BoundDeclaredInPredicate declaredIn => All(declaredIn.Operand),
            BoundViaPredicate via => All(via.Method),
            BoundScanPredicate scan => scan.Lines.SelectMany(line => All(line.Declaration)),
            BoundInPredicate @in => All(@in.Operand),
        };
    }
}
