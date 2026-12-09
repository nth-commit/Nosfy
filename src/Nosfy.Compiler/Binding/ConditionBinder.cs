using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;
using Kind = Nosfy.Compiler.Language.NosfyGrammar.Kind;
using Node = Nosfy.Compiler.Language.NosfyGrammar.Node;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds conditions: the lines of a selector or an effect, and the operands of `not`, `or`,
    /// `in`, `to`, `either`, `neither` and the relations.
    /// </summary>
    internal sealed class ConditionBinder : SectionBinder
    {
        public ConditionBinder(BindSession session)
            : base(session)
        {
        }

        /// <summary>
        /// One of a body's conditions in order: a factor, an `or` of terms, an `in` or `to`
        /// keyword, or a line that didn't parse. Juxtaposed factors join the lines' AND, so
        /// `type X` then `to Y` is all(type, X, to(Y)).
        /// </summary>
        public union Segment(NosfyGrammar.FactorSyntax, NosfyGrammar.OrExprSyntax, NosfyGrammar.LocateSyntax, ConversionSegment, Unread);

        /// <summary>
        /// `X as Y`: a line's conditions before `as`, which test the type converted from, and the
        /// conversion. Only an effect's verb lines may hold one: it makes the occurrence a conversion.
        /// </summary>
        public sealed record ConversionSegment(NosfyGrammar.OrExprSyntax? Source, NosfyGrammar.ConversionSyntax Conversion)
        {
            public TextSpan Span => TextSpan.FromBounds(Source?.Node.Span.Start ?? Conversion.Node.Span.Start, Conversion.Node.Span.End);
        }

        /// <summary>
        /// A line the parser couldn't read or read out of place, or conditions it found none of.
        /// The parser reported why; a condition holding one can't be bound, and says nothing more.
        /// </summary>
        public sealed record Unread
        {
            public static readonly Unread Line = new Unread();
        }

        /// <summary>An effect's conditions, as <see cref="Parts"/> reads them.</summary>
        /// <param name="Occurrence">The conditions of each of the occurrence's lines: the effect's own line, if it has any, and the lines under it before the first clause.</param>
        public sealed record EffectParts(ImmutableArray<ImmutableArray<Segment>> Occurrence, ImmutableArray<EffectClause> Clauses);

        /// <summary>`in`, `to` or `when`, with its conditions, joined by AND.</summary>
        /// <param name="Kind">Null when the parser stopped before the keyword.</param>
        public sealed record EffectClause(Token Keyword, NosfyGrammar.ClauseKind? Kind, ImmutableArray<Segment> Segments);

        public static List<Segment> Segments(IReadOnlyList<NosfyGrammar.BlockLine> lines)
        {
            var segments = new List<Segment>();
            foreach (var line in lines)
            {
                switch (line.Value)
                {
                    case NosfyGrammar.LineSyntax read:
                        AddLine(read, segments);
                        break;
                    case NosfyGrammar.ErrorSyntax or NosfyGrammar.MisplacedSyntax:
                        segments.Add(Unread.Line);
                        break;
                }
            }

            if (segments.Count == 0)
            {
                segments.Add(Unread.Line);
            }

            return segments;
        }

        /// <summary>
        /// An effect's conditions: its verb's, line by line, then each clause with the conditions
        /// on its line and the lines under it. A line the parser couldn't read is an
        /// <see cref="Unread"/> where it stands. A verb with no conditions has no occurrence, as in
        /// a 'forbid' of everything in a place.
        /// </summary>
        public static EffectParts Parts(NosfyGrammar.VerbSyntax verb, IEnumerable<NosfyGrammar.ClauseSyntax> clauses) =>
            new EffectParts(
                verb.Conditions == null ? ImmutableArray<ImmutableArray<Segment>>.Empty : ConditionLines(verb.Conditions),
                clauses.Select(clause => new EffectClause(Keyword(clause.Node), clause.Kind, ConditionLines(clause.Conditions).SelectMany(line => line).ToImmutableArray())).ToImmutableArray());

        /// <summary>The segments of a verb's or clause's lines, one list per line. Missing conditions are one <see cref="Unread"/>.</summary>
        private static ImmutableArray<ImmutableArray<Segment>> ConditionLines(NosfyGrammar.ConditionsSyntax? conditions)
        {
            if (conditions == null)
            {
                return ImmutableArray.Create(ImmutableArray.Create<Segment>(Unread.Line));
            }

            return conditions.Lines.Select(LineSegments).ToImmutableArray();
        }

        private static ImmutableArray<Segment> LineSegments(NosfyGrammar.ConditionBlockLine line)
        {
            var segments = new List<Segment>();
            switch (line.Value)
            {
                case NosfyGrammar.ConditionLineSyntax read when read.Conversion is { } conversion:
                    segments.Add(new ConversionSegment(read.OrExpr, conversion));
                    break;
                case NosfyGrammar.ConditionLineSyntax read:
                    AddOr(read.OrExpr, segments);
                    break;
                default:
                    segments.Add(Unread.Line);
                    break;
            }

            return segments.ToImmutableArray();
        }

        private static List<Segment> Segments(NosfyGrammar.LineSyntax line)
        {
            var segments = new List<Segment>();
            AddLine(line, segments);
            return segments;
        }

        // Line ::= OrExpr Conversion? Locate? | Locate, and Locate ::= 'in' OrExpr | 'to' OrExpr
        private static void AddLine(NosfyGrammar.LineSyntax line, List<Segment> segments)
        {
            if (line.Conversion is { } conversion)
            {
                segments.Add(new ConversionSegment(line.OrExpr, conversion));
            }
            else
            {
                AddOr(line.OrExpr, segments);
            }

            if (line.Locate is { } locate)
            {
                segments.Add(locate);
                AddOr(locate.OrExpr, segments);
            }
        }

        // OrExpr ::= Term ( 'or' Term )*, and Term ::= Factor+
        private static void AddOr(NosfyGrammar.OrExprSyntax? or, List<Segment> segments)
        {
            if (or == null)
            {
                return;
            }

            if (or.Terms.Count != 1)
            {
                segments.Add(or);
                return;
            }

            foreach (var factor in or.Terms[0].Factors)
            {
                segments.Add(factor);
            }
        }

        /// <summary>Where a segment is, for errors.</summary>
        public static TextSpan SpanOf(Segment segment) => segment switch
        {
            NosfyGrammar.FactorSyntax factor => factor.Node.Span,
            NosfyGrammar.OrExprSyntax or => or.Node.Span,
            NosfyGrammar.LocateSyntax locate => locate.Node.Span,
            ConversionSegment conversion => conversion.Span,
            Unread => default,
        };

        /// <summary>
        /// What a condition of the occurrence attaches it to: `attribute T`, `modifier M`, a name
        /// test or `file "G"`, not inside `not` or parentheses. Null for any other condition.
        /// </summary>
        public static object? Attached(Segment segment) =>
            segment is NosfyGrammar.FactorSyntax factor && factor.Choice?.Value is NosfyGrammar.PrimarySyntax primary
                ? primary.Choice?.Value switch
                {
                    NosfyGrammar.AttributePrimarySyntax attribute => attribute,
                    NosfyGrammar.ModifierPrimarySyntax modifier => modifier,
                    NosfyGrammar.NameTestSyntax test => test,
                    NosfyGrammar.FilePrimarySyntax file => file,
                    _ => null,
                }
                : null;

        /// <summary>
        /// The `implements X` or `derives X` a factor is, not inside `not` or parentheses; null for
        /// any other factor. A `require` with no attribute, modifier, name or file makes its first
        /// one the occurrence.
        /// </summary>
        public static RelationFactor? RelationOf(NosfyGrammar.FactorSyntax factor) =>
            factor.Choice?.Value is NosfyGrammar.PrimarySyntax primary
                ? primary.Choice?.Value switch
                {
                    NosfyGrammar.ImplementsPrimarySyntax implements => new RelationFactor(BoundRelation.Implements, primary.Node, implements.Factor),
                    NosfyGrammar.DerivesPrimarySyntax derives => new RelationFactor(BoundRelation.Derives, primary.Node, derives.Factor),
                    _ => null,
                }
                : null;

        /// <summary>A relation's operand, which tests a type on its own.</summary>
        public Bound<BoundPredicate> BindRelationOperand(NosfyGrammar.FactorSyntax operand) => BindFactor(operand, ConditionContext.Symbol);

        /// <summary>
        /// Lowers the conditions from <paramref name="from"/> on, joined by AND. An `in` or `to`
        /// takes every condition after it as its operand.
        /// </summary>
        public Bound<BoundPredicate> BindConditions(IReadOnlyList<Segment> segments, int from, ConditionContext context)
        {
            var at = -1;
            for (var i = from; i < segments.Count && at < 0; i++)
            {
                if (segments[i] is NosfyGrammar.LocateSyntax)
                {
                    at = i;
                }
            }

            var operands = segments.Skip(from).Take((at >= 0 ? at : segments.Count) - from).ToList();
            var bound = BindOperands(operands, context);
            if (at < 0 || segments[at] is not NosfyGrammar.LocateSyntax locate)
            {
                return bound.Select(And);
            }

            return bound.Zip(BindLocate(locate, segments, at + 1, context), (all, located) => And(all.Add(located)));
        }

        private static BoundPredicate And(ImmutableArray<BoundPredicate> predicates) =>
            predicates.Length == 1 ? predicates[0] : new BoundAndPredicate(predicates);

        private Bound<BoundPredicate> BindSegment(Segment segment, ConditionContext context) => segment switch
        {
            NosfyGrammar.FactorSyntax factor => BindFactor(factor, context),
            NosfyGrammar.OrExprSyntax or => BindOr(or, context),

            // A locate keyword is bound with the conditions after it, in BindConditions.
            NosfyGrammar.LocateSyntax => Bound<BoundPredicate>.Failed,

            // An effect binds its own conversion, in EffectBinder; anywhere else it is misplaced.
            ConversionSegment conversion => MisplacedConversion(conversion, context),

            // The parser reported why the line is broken; nothing more to say about it.
            Unread => Bound<BoundPredicate>.Failed,
        };

        /// <summary>Reports an `as` that isn't on one of an effect's verb lines, and what is wrong inside it.</summary>
        private Bound<BoundPredicate> MisplacedConversion(ConversionSegment conversion, ConditionContext context)
        {
            var keyword = Keyword(conversion.Conversion.Node);
            var misplaced = Error(keyword.Span, context.Place == ConditionPlace.Symbol
                ? "'as' makes an effect's occurrence a conversion, so it can't be used here: selectors, and the operands of 'in', 'to', 'derives', 'implements', 'returns', 'as' and 'via', test a symbol on its own"
                : "'as' makes the effect's occurrence a conversion, so it goes on the lines of its 'forbid' or 'restrict', outside parentheses, 'either' and 'neither'");
            var (source, target) = BindConversionParts(conversion);
            return Fail<BoundPredicate>(new[] { misplaced }.Concat(source.Problems).Concat(target.Problems));
        }

        /// <summary>The conditions on the two sides of `as`, each testing a type on its own.</summary>
        public (Bound<BoundPredicate> Source, Bound<BoundPredicate> Target) BindConversionParts(ConversionSegment conversion) =>
            (conversion.Source is { } source ? BindOr(source, ConditionContext.Symbol) : Bound<BoundPredicate>.Failed,
             conversion.Conversion.Factor is { } target ? BindFactor(target, ConditionContext.Symbol) : Bound<BoundPredicate>.Failed);

        // OrExpr ::= Term ( 'or' Term )*
        private Bound<BoundPredicate> BindOr(NosfyGrammar.OrExprSyntax or, ConditionContext context) =>
            or.Terms.Count == 1
                ? BindTerm(or.Terms[0], context)
                : BindJoined(or.Terms, t => t.Factors is { Count: 1 } one ? NameTestOf(one[0]) : null, t => BindTerm(t, context))
                    .Select(operands => (BoundPredicate)new BoundOrPredicate(operands));

        // Term ::= Factor+
        private Bound<BoundPredicate> BindTerm(NosfyGrammar.TermSyntax term, ConditionContext context)
        {
            var factors = term.Factors;
            return factors.Count == 1
                ? BindFactor(factors[0], context)
                : BindJoined(factors, f => NameTestOf(f), f => BindFactor(f, context)).Select(operands => (BoundPredicate)new BoundAndPredicate(operands));
        }

        // Factor ::= 'not' Factor | Primary
        private Bound<BoundPredicate> BindFactor(NosfyGrammar.FactorSyntax factor, ConditionContext context) => factor.Choice switch
        {
            NosfyGrammar.NotFactorSyntax not => not.Factor is { } operand
                ? BindFactor(operand, context).Select(bound => (BoundPredicate)new BoundNotPredicate(bound))
                : Bound<BoundPredicate>.Failed,
            NosfyGrammar.PrimarySyntax primary => BindPrimary(primary, context),
            null => Bound<BoundPredicate>.Failed,
        };

        /// <summary>Lowers the conditions the engine can test.</summary>
        private Bound<BoundPredicate> BindPrimary(NosfyGrammar.PrimarySyntax primary, ConditionContext context)
        {
            var failed = Bound<BoundPredicate>.Failed;
            TextSpan span = primary.Node.Span;
            return primary.Choice switch
            {
                NosfyGrammar.ParenthesizedPrimarySyntax parenthesized => parenthesized.Line is { } line ? BindConditions(Segments(line), 0, context) : failed,
                NosfyGrammar.IdentifierToken name => BindSelectorReference(name),
                NosfyGrammar.PatternSyntax { HasWildcards: true } pattern => References.BindGlob(pattern),
                NosfyGrammar.PatternSyntax pattern => References.BindSymbol(pattern.PatternParts.Select(p => p.Choice?.Value).OfType<NosfyGrammar.NamePartSyntax>().ToList(), pattern.Node.Span),

                // A symbol kind or a bare modifier.
                NosfyGrammar.SymbolKind => Of(new BoundKeywordPredicate(primary.Node.Words())),
                NosfyGrammar.Modifier => Of(new BoundKeywordPredicate(primary.Node.Words())),
                NosfyGrammar.NestedPrimarySyntax => Of(new BoundKeywordPredicate("nested")),
                NosfyGrammar.AnyPrimarySyntax => Of(new BoundKeywordPredicate("any")),
                NosfyGrammar.IsPrimarySyntax @is => @is.SymbolRef?.TypeRef is { } symbol ? References.BindIs(symbol) : failed,
                NosfyGrammar.DerivesPrimarySyntax derives => BindRelation(BoundRelation.Derives, derives.Factor),
                NosfyGrammar.ImplementsPrimarySyntax implements => BindRelation(BoundRelation.Implements, implements.Factor),
                NosfyGrammar.ReturnsPrimarySyntax returns => BindRelation(BoundRelation.Returns, returns.Factor),
                NosfyGrammar.ParametersPrimarySyntax parameters => BindParameters(parameters),
                NosfyGrammar.AssemblyPrimarySyntax => Fail<BoundPredicate>(NotSupported(span, "'assembly'")),
                NosfyGrammar.AttributePrimarySyntax attribute => attribute.TypeRef is { } type
                    ? References.BindAttributeType(type).Select(bound => (BoundPredicate)new BoundAttributePredicate(bound))
                    : failed,
                NosfyGrammar.ModifierPrimarySyntax modifier => ModifierText(modifier.Node) is { } keyword ? Of(new BoundModifierPredicate(keyword)) : failed,
                NosfyGrammar.NameTestSyntax test => NameBinder.BindNameShape(new[] { test }).Select(shape => (BoundPredicate)new BoundNamePredicate(shape)),
                NosfyGrammar.FilePrimarySyntax file => NameBinder.BindFileGlob(file).Select(glob => (BoundPredicate)new BoundFilePredicate(glob)),
                NosfyGrammar.EitherPrimarySyntax either => either.Block is { } block
                    ? BindBlock(block, context).Select(operands => (BoundPredicate)new BoundOrPredicate(operands))
                    : failed,
                NosfyGrammar.NeitherPrimarySyntax neither => neither.Block is { } block
                    ? BindBlock(block, context).Select(operands => (BoundPredicate)new BoundNotPredicate(new BoundOrPredicate(operands)))
                    : failed,
                NosfyGrammar.CustomPrimarySyntax custom => custom.Identifier is { } method ? BindCustom(method, context) : failed,
                NosfyGrammar.ExpressionPrimarySyntax => BindExpression(span, context),
                NosfyGrammar.ViaPrimarySyntax via => BindVia(via, context),
                null => failed,
            };
        }

        private static Bound<BoundPredicate> Of(BoundPredicate predicate) => Bound<BoundPredicate>.Of(predicate);

        /// <summary>The lines of an `either` or `neither` block: one operand each.</summary>
        private Bound<ImmutableArray<BoundPredicate>> BindBlock(NosfyGrammar.BlockSyntax block, ConditionContext context)
        {
            // A line the parser couldn't read, or read out of place, is reported already.
            var lines = block.Node.Children.OfType<NosfyGrammar.Node>()
                .Select(child => NosfyGrammar.LineSyntax.From(child) is { } line && line.Node.ErrorAtEnd() == null ? Segments(line) : null)
                .ToList();
            return BindJoined(
                lines,
                segments => segments is { Count: 1 } one ? NameTestOf(one[0]) : null,
                segments => segments == null ? Bound<BoundPredicate>.Failed : BindConditions(segments, 0, context));
        }

        /// <summary>
        /// `in` tests the declarations around a symbol or reference. A `restrict`'s top-level `to`
        /// is bound with its effect, so any `to` here is misplaced.
        /// </summary>
        /// <param name="from">Where the locate's operand starts: every condition after the keyword.</param>
        public Bound<BoundPredicate> BindLocate(NosfyGrammar.LocateSyntax locate, IReadOnlyList<Segment> segments, int from, ConditionContext context)
        {
            var keyword = Keyword(locate.Node);
            if (keyword.Text == "in")
            {
                // The operand tests declarations, each on its own.
                return BindConditions(segments, from, ConditionContext.Symbol).Select(operand => (BoundPredicate)new BoundInPredicate(operand));
            }

            var misplaced = context.Place == ConditionPlace.Symbol
                ? Error(keyword.Span, $"'{keyword.Text}' can't be used here: selectors, and the operands of 'in', 'to', 'derives', 'implements', 'returns', 'as' and 'via', test a symbol on its own; use 'in' for the declarations around it")
                : Error(keyword.Span, context.Place == ConditionPlace.Restrict
                    ? "'to' goes on a line of its own in an 'effect' block, after the 'restrict', as in 'to Contoso.**.Composition'"
                    : "'to' belongs to 'restrict'; use 'in' to say where an occurrence is");

            // Bind the operand only for what is wrong inside it.
            return Fail<BoundPredicate>(new[] { misplaced }.Concat(BindConditions(segments, from, ConditionContext.Symbol).Problems));
        }

        /// <summary>
        /// `custom Name` binds to a static method on the generated analyzer's partial class, by its
        /// signature. A method that takes a Reference tests a reference, so it can only be one of a
        /// reference occurrence's conditions.
        /// </summary>
        private Bound<BoundPredicate> BindCustom(NosfyGrammar.IdentifierToken method, ConditionContext context)
        {
            var name = method.Text;
            if (Session.Customs == null)
            {
                return Of(new BoundCustomPredicate(name, CustomForm.Symbol, method.Span));
            }

            var overloads = Session.Customs.Find(Session.AnalyzerType, name);
            if (overloads.IsEmpty)
            {
                return Fail<BoundPredicate>(Error(method.Span, $"'custom {name}' calls a static method {name} on the partial class {Session.AnalyzerType}, and it has none; add one such as 'static bool {name}(ISymbol symbol)'"));
            }

            var usable = overloads.Where(o => o.Form is { } f && f != CustomForm.Fix).ToList();
            if (usable.Count == 0)
            {
                return Fail<BoundPredicate>(Error(method.Span, $"'custom {name}' can't call {overloads[0].Signature}; it calls 'static bool {name}(ISymbol symbol)' or 'static bool {name}(Reference reference)', or a 'static Func<ISymbol, bool> {name}(Compilation compilation)' or 'static Func<Reference, bool> {name}(Compilation compilation)' that returns the test"));
            }

            if (usable.Count > 1)
            {
                return Fail<BoundPredicate>(Error(method.Span, $"'custom {name}' could call more than one overload of {name} ({string.Join(", ", usable.Select(u => u.Signature))}); keep one"));
            }

            var form = usable[0].Form!.Value;
            if (form is CustomForm.Reference or CustomForm.ReferenceSetup)
            {
                if (context.Place == ConditionPlace.Symbol)
                {
                    return Fail<BoundPredicate>(Error(method.Span, $"'custom {name}' takes a Reference, but selectors, and the operands of 'in', 'to', 'derives', 'implements', 'returns', 'as' and 'via', test a symbol on its own; take an ISymbol instead"));
                }

                if (context.AttachedOccurrence is { } attached)
                {
                    return Fail<BoundPredicate>(Error(method.Span, $"'custom {name}' takes a Reference, but this effect's occurrence is {attached}, and its conditions test the declaration carrying it; take an ISymbol instead"));
                }
            }

            return Of(new BoundCustomPredicate(name, form, method.Span));
        }

        /// <summary>
        /// `expression` tests whether a reference or conversion is in an expression tree, so it can only be one of such an
        /// occurrence's conditions.
        /// </summary>
        private static Bound<BoundPredicate> BindExpression(TextSpan span, ConditionContext context)
        {
            if (context.Place == ConditionPlace.Symbol)
            {
                return Fail<BoundPredicate>(Error(span, "'expression' tests whether an occurrence is inside an expression tree, but selectors, and the operands of 'in', 'to', 'derives', 'implements', 'returns', 'as' and 'via', test a symbol on its own; put it among the effect's conditions"));
            }

            if (context.AttachedOccurrence is { } attached)
            {
                return Fail<BoundPredicate>(Error(span, $"'expression' tests whether a reference or conversion is inside an expression tree, and this effect's occurrence is {attached}, which a declaration carries"));
            }

            return Of(BoundExpressionPredicate.Instance);
        }

        /// <summary>
        /// `via M` tests the member a conversion's value is passed to, so it can only be one of a
        /// conversion occurrence's conditions. Its operand tests the member on its own.
        /// </summary>
        private Bound<BoundPredicate> BindVia(NosfyGrammar.ViaPrimarySyntax via, ConditionContext context)
        {
            var keyword = Keyword(via.Node).Span;
            var misplaced = context.Place == ConditionPlace.Symbol
                ? Error(keyword, "'via' tests the method a converted value is passed to, but selectors, and the operands of 'in', 'to', 'derives', 'implements', 'returns', 'as' and 'via', test a symbol on its own; put it among the effect's conditions")
                : !context.Conversion
                    ? Error(keyword, "'via' tests the method a converted value is passed to, so it belongs to an effect with 'as', as in 'forbid System.Linq.IQueryable as System.Collections.IEnumerable not via System.Linq.Queryable.*'")
                    : null;
            var operand = via.Factor != null ? BindFactor(via.Factor, ConditionContext.Symbol) : Bound<BoundPredicate>.Failed;
            return misplaced == null
                ? operand.Select(method => (BoundPredicate)new BoundViaPredicate(method))
                : Fail<BoundPredicate>(new[] { misplaced }.Concat(operand.Problems));
        }

        private Bound<BoundPredicate> BindRelation(BoundRelation kind, NosfyGrammar.FactorSyntax? operand) =>
            operand != null
                ? BindFactor(operand, ConditionContext.Symbol).Select(bound => (BoundPredicate)new BoundRelationPredicate(kind, bound))
                : Bound<BoundPredicate>.Failed;

        /// <summary>`parameters (T, …)`: each name must be a type, so a C# type keyword stands for its System type.</summary>
        private Bound<BoundPredicate> BindParameters(NosfyGrammar.ParametersPrimarySyntax parameters)
        {
            var list = parameters.ParameterList?.TypeRefs ?? Array.Empty<NosfyGrammar.TypeRefSyntax>();
            return Bound.All(list, References.BindType)
                .SelectMany(types => parameters.Contains && types.Count == 0
                    ? Fail<BoundPredicate>(Error(parameters.Node.Span, "'parameters contains ()' holds for every method; list the types to look for, as in 'parameters contains (string)'"))
                    : Of(new BoundParametersPredicate(parameters.Contains, types.ToImmutableArray())));
        }

        /// <summary>A single name in a condition: a C# type keyword names that type; any other name is a selector.</summary>
        private Bound<BoundPredicate> BindSelectorReference(NosfyGrammar.IdentifierToken reference)
        {
            if (ReferenceBinder.CSharpTypeNames.TryGetValue(reference.Text, out var metadataName))
            {
                return Of(new BoundSymbolPredicate(metadataName, reference.Span, ImmutableArray<BoundName>.Empty));
            }

            return Selectors.Refer(reference) switch
            {
                (false, _) when Session.Facts.Aliases.Targets.TryGetValue(reference.Text, out var target) =>
                    Fail<BoundPredicate>(Error(reference.Span, $"'{reference.Text}' is an alias, which shortens other names; to use it as a condition, replace the alias with a selector, as in 'selector {reference.Text} {target}'")),
                (false, _) => Fail<BoundPredicate>(Error(reference.Span, $"No selector is named '{reference.Text}'; a single name must be a selector or a C# type keyword such as 'bool'")),
                (true, { } loop) => Of(new BoundSelectorPredicate(reference.Text, reference.Span)).With(loop),
                (true, null) => Of(new BoundSelectorPredicate(reference.Text, reference.Span)),
            };
        }

        /// <summary>
        /// Operands that all hold. Name tests among them join into one test of the name, since
        /// the prefix and suffix come off before the case is checked.
        /// </summary>
        public Bound<ImmutableArray<BoundPredicate>> BindOperands(IReadOnlyList<Segment> operands, ConditionContext context) =>
            BindJoined(operands, NameTestOf, o => BindSegment(o, context));

        /// <summary>
        /// Binds operands side by side, joining the name tests among them into one test, as
        /// <see cref="BindOperands"/> does for an AND. An `or` and an `either` block bind their
        /// operands the same way.
        /// </summary>
        /// <param name="nameTestOf">The name test an operand is on its own; null for any other operand.</param>
        private static Bound<ImmutableArray<BoundPredicate>> BindJoined<T>(IReadOnlyList<T> operands, Func<T, NosfyGrammar.NameTestSyntax?> nameTestOf, Func<T, Bound<BoundPredicate>> bind)
        {
            // The name tests bind together, where the first of them stands.
            var nameTests = operands.Select(nameTestOf).OfType<NosfyGrammar.NameTestSyntax>().ToList();
            return Bound.All(
                    operands.Where(o => nameTestOf(o) is not { } test || test.Node == nameTests[0].Node),
                    o => nameTestOf(o) == null
                        ? bind(o)
                        : NameBinder.BindNameShape(nameTests).Select(shape => (BoundPredicate)new BoundNamePredicate(shape)))
                .Select(bound => bound.ToImmutableArray());
        }

        /// <summary>The name test a segment is, not inside `not` or parentheses; null for any other.</summary>
        private static NosfyGrammar.NameTestSyntax? NameTestOf(Segment segment) =>
            segment is NosfyGrammar.FactorSyntax factor && factor.Choice?.Value is NosfyGrammar.PrimarySyntax primary
                ? primary.Choice?.Value as NosfyGrammar.NameTestSyntax
                : null;
    }

    /// <summary>`implements X` or `derives X` as a factor of its own.</summary>
    /// <param name="Node">The whole condition, keyword and operand.</param>
    /// <param name="Operand">X; null when the parser stopped before it.</param>
    internal sealed record RelationFactor(BoundRelation Relation, Node Node, NosfyGrammar.FactorSyntax? Operand)
    {
        public string Keyword => Relation == BoundRelation.Implements ? "implements" : "derives";
    }

    /// <summary>Where a condition is, which decides what `in`, `at` and `to` may do there.</summary>
    internal enum ConditionPlace
    {
        /// <summary>An effect's conditions: they test an occurrence, and `in` tests where it is.</summary>
        Effect,

        /// <summary>A `restrict`'s conditions, where `to` belongs.</summary>
        Restrict,

        /// <summary>A selector, or the operand of a relation: a symbol on its own, where `at` and `to` mean nothing.</summary>
        Symbol,
    }

    /// <summary>What a condition's parent tells it: where it is, and the occurrence its effect attaches to or converts, if any.</summary>
    /// <param name="AttachedOccurrence">
    /// The occurrence an effect's attribute, modifier, name or file makes, as in "an attribute",
    /// while that effect's other conditions bind; they test the declaration carrying it.
    /// </param>
    /// <param name="Conversion">Whether the effect's occurrence is a conversion, where `via` belongs.</param>
    internal readonly record struct ConditionContext(ConditionPlace Place, string? AttachedOccurrence = null, bool Conversion = false)
    {
        public static ConditionContext Effect => new ConditionContext(ConditionPlace.Effect);

        public static ConditionContext Restrict => new ConditionContext(ConditionPlace.Restrict);

        public static ConditionContext Symbol => new ConditionContext(ConditionPlace.Symbol);
    }
}
