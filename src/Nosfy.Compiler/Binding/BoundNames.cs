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
        public static IEnumerable<BoundName> UnderBase(BoundPredicate predicate, bool under = false) => predicate switch
        {
            BoundOrPredicate { Operands: { Length: 2 } operands } when IsAny(operands) => UnderBase(operands[0], under: false),
            BoundRelationPredicate { Relation: BoundRelation.Base } relation => UnderBase(relation.Operand, under: true),
            BoundRelationPredicate relation => UnderBase(relation.Operand, under: false),
            BoundOrPredicate or => or.Operands.SelectMany(operand => UnderBase(operand, under)),
            BoundAndPredicate and => and.Operands.SelectMany(operand => UnderBase(operand, under)),
            BoundNotPredicate not => UnderBase(not.Operand, under),
            BoundDeclaredInPredicate declaredIn => UnderBase(declaredIn.Operand, under: false),
            BoundViaPredicate via => UnderBase(via.Method, under: false),
            BoundScanPredicate scan => scan.Lines.SelectMany(line => UnderBase(line.Declaration, under: false)),
            BoundAttributePredicate attribute => UnderBase(attribute.Type, under: false),
            BoundInPredicate @in => UnderBase(@in.Operand, under: false),
            BoundSymbolPredicate symbol when under => new[] { new BoundName(Definition(symbol.Reference), symbol.Span, BoundNameKind.Symbol) },
            _ => Enumerable.Empty<BoundName>(),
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
