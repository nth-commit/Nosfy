using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds an effect: what it flags, the conditions on the occurrence, and the `in` or `to`
    /// after them. Its conditions bind in <see cref="ConditionBinder"/>.
    /// </summary>
    internal sealed class EffectBinder : SectionBinder
    {
        public EffectBinder(BindSession session)
            : base(session)
        {
        }

        /// <summary>What an effect reports, for errors.</summary>
        public static string Flags(BoundEffect effect) => effect switch
        {
            BoundForbidUse => "references",
            BoundForbidConversion => "conversions",
            BoundForbidAttribute => "attributes",
            BoundForbidModifier => "modifiers",
            BoundRequireModifier or BoundRequireAttribute or BoundRequireRelation => "declarations that lack something",
            BoundForbidName or BoundRequireName => "names",
            BoundForbidFile or BoundRequireFile => "files",
        };

        /// <summary>
        /// Binds an effect: a verb's line alone, or an `effect` block of the verb's line and its
        /// clauses, in order: `in` or `to`, then `when`. The verb's conditions are the occurrence's. An
        /// `attribute T` or `modifier M` among the occurrence's conditions makes the occurrence
        /// that attribute or keyword, name tests make it the declaration's name, and `file "G"`
        /// the declaration's document; `when` then tests the declaration it is on, and nothing
        /// else may stand beside it. A `require` takes one of these, or an `implements` or
        /// `derives`, and reports the declarations that lack it. Any other occurrence is a
        /// reference or a conversion, and all of its conditions stay on its lines.
        /// </summary>
        public Bound<BoundEffect> BindEffect(NosfyGrammar.EffectSyntax effect)
        {
            // The verb comes first, once. A line that didn't parse has its error already.
            var misplaced = new List<Problem>();
            NosfyGrammar.VerbSyntax? verbSyntax = null;
            var clauseSyntaxes = new List<NosfyGrammar.ClauseSyntax>();
            var lines = effect.Lines;
            foreach (var line in lines)
            {
                switch (line.Value)
                {
                    case NosfyGrammar.VerbSyntax another when verbSyntax != null:
                        misplaced.Add(SyntaxError(FirstToken(another.Node).Span, "An 'effect' block has one 'forbid', 'require' or 'restrict'; for several checks under one ID, use 'case' blocks"));
                        break;
                    case NosfyGrammar.VerbSyntax read:
                        if (clauseSyntaxes.Count > 0)
                        {
                            misplaced.Add(SyntaxError(FirstToken(read.Node).Span, $"'{FirstToken(read.Node).Text}' comes first in an 'effect' block, before 'in', 'to' and 'when'"));
                        }

                        verbSyntax = read;
                        break;
                    case NosfyGrammar.ClauseSyntax clause:
                        clauseSyntaxes.Add(clause);
                        break;
                }
            }

            if (verbSyntax == null)
            {
                return lines.Count == 0 || lines.Any(l => l.Value is NosfyGrammar.ErrorSyntax or NosfyGrammar.MisplacedSyntax)
                    ? Fail<BoundEffect>(misplaced)
                    : Fail<BoundEffect>(SyntaxError(FirstToken(effect.Node).Span, "An 'effect' block needs 'forbid', 'require' or 'restrict' on its first line, as in 'require modifier sealed' above 'when class'"));
            }

            var verbToken = FirstToken(verbSyntax.Node);
            var verb = verbToken.Text;
            var restrict = verb == "restrict";
            var require = verb == "require";
            var context = restrict ? ConditionContext.Restrict : ConditionContext.Effect;
            var parts = ConditionBinder.Parts(verbSyntax, clauseSyntaxes);
            var occurrence = parts.Occurrence.SelectMany(line => line).ToList();

            // The clauses come in order, each once: `in` (or a `restrict`'s `to`), then `when`.
            var wrongKind = restrict ? NosfyGrammar.ClauseKind.In : NosfyGrammar.ClauseKind.To;
            ConditionBinder.EffectClause? place = null;
            ConditionBinder.EffectClause? when = null;
            // A clause with a line that didn't parse has its syntax error, and takes no place in the order.
            foreach (var clause in parts.Clauses)
            {
                var clauseKeyword = clause.Keyword;
                var read = !clause.Segments.Any(s => s is ConditionBinder.Unread);
                var taken = clause.Kind == NosfyGrammar.ClauseKind.When ? when != null : place != null;
                var late = clause.Kind != NosfyGrammar.ClauseKind.When && when != null;
                if (clause.Kind == wrongKind)
                {
                    misplaced.Add(Error(clauseKeyword.Span, restrict
                        ? "A 'restrict' says where the occurrence is allowed with 'to', so it has no 'in'"
                        : "'to' belongs to 'restrict'; use 'in' to say where an occurrence is"));
                    misplaced.AddRange(Conditions.BindConditions(clause.Segments, 0, ConditionContext.Symbol).Problems);
                }
                else if (taken || late)
                {
                    if (read)
                    {
                        misplaced.Add(SyntaxError(clauseKeyword.Span, taken
                            ? $"An effect has one '{clauseKeyword.Text}'; put all of its conditions on its line or the lines under it"
                            : $"'{clauseKeyword.Text}' comes before 'when'"));
                    }
                }
                else if (clause.Kind == NosfyGrammar.ClauseKind.When)
                {
                    when = clause;
                }
                else
                {
                    place = clause;
                }
            }

            // `X as Y` makes the occurrence a conversion: X tests the type converted from, Y the type
            // converted to, and the other conditions test the converted-from type where it is.
            var conversions = occurrence.Select(s => s is ConditionBinder.ConversionSegment c ? c : null).OfType<ConditionBinder.ConversionSegment>().ToList();
            var conversion = conversions.FirstOrDefault();

            // The first attribute, modifier, name test or file decides what the occurrence is, and
            // name tests side by side make up one name. In a `require`, so does the first
            // `implements` or `derives`. `or` joins whole conditions, so an `or` holding that
            // relation reads as '(implements A) or B', which no declaration can be asked for.
            var itemIndex = -1;
            RelationFactor? relation = null;
            NosfyGrammar.OrExprSyntax? relationOr = null;
            RelationFactor? relationInOr = null;
            for (var i = 0; i < occurrence.Count && itemIndex < 0; i++)
            {
                if (ConditionBinder.Attached(occurrence[i]) != null)
                {
                    itemIndex = i;
                }
                else if (require && conversion == null && occurrence[i] is NosfyGrammar.FactorSyntax factor && ConditionBinder.RelationOf(factor) is { } found)
                {
                    relation = found;
                    itemIndex = i;
                }
                else if (require && conversion == null && occurrence[i] is NosfyGrammar.OrExprSyntax alternatives
                    && alternatives.Terms.SelectMany(t => t.Factors).Select(ConditionBinder.RelationOf).FirstOrDefault(r => r != null) is { } inOr)
                {
                    relationOr = alternatives;
                    relationInOr = inOr;
                    itemIndex = i;
                }
            }

            var first = itemIndex >= 0 ? ConditionBinder.Attached(occurrence[itemIndex]) : null;
            var attribute = first as NosfyGrammar.AttributePrimarySyntax;
            var modifier = first as NosfyGrammar.ModifierPrimarySyntax;
            var file = first as NosfyGrammar.FilePrimarySyntax;
            var nameIndexes = first is NosfyGrammar.NameTestSyntax ? Enumerable.Range(0, occurrence.Count).Where(i => ConditionBinder.Attached(occurrence[i]) is NosfyGrammar.NameTestSyntax).ToList() : new List<int>();
            var nameTests = nameIndexes.Select(i => (NosfyGrammar.NameTestSyntax)ConditionBinder.Attached(occurrence[i])!).ToList();
            var keyword = modifier == null ? null : ModifierText(modifier.Node);
            var attached = attribute != null ? $"attribute {attribute.TypeRef}"
                : modifier != null ? $"modifier {keyword}"
                : nameTests.Count > 0 ? string.Join(" ", nameTests.Select(NameBinder.Describe))
                : file != null ? $"file \"{file.String?.Text}\""
                : null;
            TextSpan attachedSpan = attribute != null ? attribute.Node.Span
                : modifier != null ? modifier.Node.Span
                : file != null ? file.Node.Span
                : nameTests.Count > 0 ? TextSpan.FromBounds(nameTests[0].Node.Span.Start, nameTests[nameTests.Count - 1].Node.Span.End)
                : default;
            var declared = attached != null || relation != null || relationOr != null;

            // Beside an attribute, modifier, name, file or relation, a condition on the occurrence's
            // lines would test the declaration, which is what `when` is for.
            var occurrenceIndexes = nameIndexes.Count > 0 ? nameIndexes : itemIndex >= 0 ? new List<int> { itemIndex } : new List<int>();
            if (declared)
            {
                var at = 0;
                foreach (var line in parts.Occurrence)
                {
                    var beside = Enumerable.Range(at, line.Length)
                        .Where(i => !occurrenceIndexes.Contains(i) && occurrence[i] is not (ConditionBinder.ConversionSegment or ConditionBinder.Unread))
                        .ToList();
                    if (beside.Count > 0)
                    {
                        var span = TextSpan.FromBounds(ConditionBinder.SpanOf(occurrence[beside[0]]).Start, ConditionBinder.SpanOf(occurrence[beside[beside.Count - 1]]).End);
                        misplaced.Add(Error(span, "Conditions on the declaration go in 'when', as in 'when method'"));
                    }

                    at += line.Length;
                }
            }

            var problems = new List<Problem>(misplaced);
            problems.AddRange(conversions.Skip(1)
                .Select(extra => Error(Keyword(extra.Conversion.Node).Span, "An occurrence is one conversion, and this effect already has an 'as'; put this check in a rule of its own")));
            if (conversion != null && attached != null)
            {
                problems.Add(Error(Keyword(conversion.Conversion.Node).Span, $"An occurrence is one attribute, modifier, name, file or conversion, and this effect's is '{attached}'"));
            }

            var required = relation == null ? null : $"{relation.Keyword} {(relation.Operand is { } requiredOperand ? Written(requiredOperand.Node) : "")}".TrimEnd();

            // The declaration's conditions are `when`'s; a reference's or a conversion's are on its own lines.
            var conditions = declared
                ? (IReadOnlyList<ConditionBinder.Segment>)(when?.Segments ?? ImmutableArray<ConditionBinder.Segment>.Empty)
                : occurrence.Where(s => s is not ConditionBinder.ConversionSegment).ToList();
            var occurs = attribute != null ? "an attribute" : modifier != null ? "a modifier" : nameTests.Count > 0 ? "a name" : file != null ? "a file"
                : relation != null ? $"'{relation.Keyword}'"
                : null;
            var bound = Conditions.BindOperands(conditions, context with { AttachedOccurrence = occurs, Conversion = conversion != null });

            // An attribute without its type has a syntax error, so it fails.
            var attributeType = attribute == null ? Bound<BoundAttributeType>.Absent
                : attribute.TypeRef is { } typeName ? References.BindAttributeType(typeName)
                : Bound<BoundAttributeType>.Failed;
            var shape = nameTests.Count > 0 ? NameBinder.BindNameShape(nameTests) : Bound<BoundNameShape>.Absent;
            var glob = file != null ? NameBinder.BindFileGlob(file) : Bound<string>.Absent;
            var relatedType = relation == null ? Bound<BoundPredicate>.Absent
                : relation.Operand is { } relatedOperand ? Conditions.BindRelationOperand(relatedOperand)
                : Bound<BoundPredicate>.Failed;
            var (source, converted) = conversion != null
                ? Conditions.BindConversionParts(conversion)
                : (Bound<BoundPredicate>.Absent, Bound<BoundPredicate>.Absent);
            problems.AddRange(bound.Problems.Concat(attributeType.Problems).Concat(shape.Problems).Concat(glob.Problems).Concat(relatedType.Problems).Concat(source.Problems).Concat(converted.Problems));
            var variables = BindVariables(verb, occurrence, relation == null ? -1 : itemIndex, relation, when?.Segments ?? ImmutableArray<ConditionBinder.Segment>.Empty, place?.Segments ?? ImmutableArray<ConditionBinder.Segment>.Empty);
            problems.AddRange(variables.Problems);

            // What a `require` or `restrict` lacks, in order; each fails the effect.
            var lacks = new List<Problem?>
            {
                require && conversion != null
                    ? Error(Keyword(conversion.Conversion.Node).Span, "'as' makes the occurrence a conversion, which 'forbid' and 'restrict' report; a 'require' needs what each declaration must have, such as 'modifier sealed'")
                    : null,
                require && conversion == null && !declared
                    ? Error(verbToken.Span, "A 'require' needs what each declaration must have, such as 'modifier sealed', 'attribute Serializable', 'suffix \"Async\"', 'file \"{name}.cs\"' or 'implements System.IDisposable'")
                    : null,
                !require && !declared && when != null && !(restrict && occurrence.Count == 0)
                    ? Error(when.Keyword.Span, occurrence.Count == 0
                        ? $"'when' tests the declaration that carries the occurrence, and this effect has none; write an attribute, modifier, name or file on the '{verb}' line, as in 'forbid attribute System.ObsoleteAttribute'"
                        : $"A {(conversion != null ? "conversion" : "reference")}'s conditions go with the occurrence; 'when' tests the declaration that carries an attribute, modifier, name or file, or a 'require''s relation")
                    : null,
                !require && !restrict && occurrence.Count == 0 && place == null && when == null && misplaced.Count == 0
                    ? Error(verbToken.Span, "A 'forbid' needs what it forbids, such as a name or a selector, or an 'in' for everything in a place, as in 'forbid' and 'in Contoso.Domain' in an 'effect' block")
                    : null,
                relationOr != null && relationInOr != null
                    ? Error(relationOr.Node.Span, $"'or' joins whole conditions, so this reads as '({relationInOr.Keyword} …) or …', which a 'require' can't ask of a declaration; to require any of several types, put them in parentheses, as in '{relationInOr.Keyword} (A or B)'")
                    : null,
                require && glob.TryGet(out var requiredGlob) && requiredGlob.IndexOfAny(new[] { '*', '?' }) >= 0
                    ? Error(file!.String!.Span, "A 'require file' with a wildcard can't say which file name would satisfy it; give the whole name, as in 'file \"{name}.cs\"'")
                    : null,
                require && nameTests.FirstOrDefault(t => NameBinder.NameKeyword(t).Text == "word") is { } word
                    ? Error(NameBinder.NameKeyword(word).Span, "A 'require' with 'word' can't say which name would satisfy it; require a 'prefix' or 'suffix', or use 'word' in a 'forbid'")
                    : null,
                require && (attached ?? required) is { } must && when == null && place == null && misplaced.Count == 0
                    ? Error(verbToken.Span, $"A 'require' needs 'when' or 'in' to say which declarations must have '{must}', as in 'require modifier sealed' and 'when class' in an 'effect' block")
                    : null,
                require && keyword == "const"
                    ? Error(attachedSpan, "A const needs a constant value, so adding the keyword can't meet 'require modifier const'; use 'forbid' for the declarations that must not be const")
                    : null,
            };

            var where = Bound<BoundPredicate>.Absent;
            var allowed = Bound<BoundPredicate>.Absent;
            if (restrict)
            {
                if (place == null)
                {
                    lacks.Add(Error(verbToken.Span, "A 'restrict' needs 'to' and where the occurrence is allowed, as in 'restrict Infrastructure' and 'to Contoso.**.Composition' in an 'effect' block"));
                }
                else
                {
                    // Like `in`'s operand, `to`'s tests declarations, each on its own.
                    allowed = Conditions.BindConditions(place.Segments, 0, ConditionContext.Symbol);
                    lacks.AddRange(allowed.Problems);
                }

                if (occurrence.Count == 0)
                {
                    lacks.Add(Error(verbToken.Span, "A 'restrict' needs an occurrence, such as a name or a selector"));
                }
            }
            else if (place != null)
            {
                // The operand tests declarations, each on its own.
                where = Conditions.BindConditions(place.Segments, 0, ConditionContext.Symbol).Select(operand => (BoundPredicate)new BoundInPredicate(operand));
                lacks.AddRange(where.Problems);
            }

            var lacking = lacks.OfType<Problem>().ToList();

            problems.AddRange(lacking);

            // The effect fails when it lacks something, beyond what is wrong inside `to` or `in`.
            var failed = !bound.HasValue || variables.Problems.Count > 0 || attributeType.IsFailed() || shape.IsFailed() || glob.IsFailed() || relatedType.IsFailed() || allowed.IsFailed() || where.IsFailed()
                || (conversion != null && (!source.HasValue || !converted.HasValue || conversions.Count > 1 || attached != null))
                || misplaced.Count > 0 || lacking.Count > allowed.Problems.Count + where.Problems.Count;
            if (failed)
            {
                return Fail<BoundEffect>(problems);
            }

            var tested = All(bound.Value.Select(b => (BoundPredicate?)b).ToArray());
            if (conversion != null)
            {
                // A conversion gets no allowance for matching its own conditions: those test a type,
                // and `to` tests the declarations around the conversion.
                BoundPredicate? placed = restrict ? new BoundNotPredicate(new BoundInPredicate(allowed.Value))
                    : where.TryGet(out var at) ? at
                    : (BoundPredicate?)null;
                var occurring = All(new BoundPredicate?[] { source.Value }.Concat(bound.Value.Select(b => (BoundPredicate?)b)).Append(placed).ToArray());
                return Bound<BoundEffect>.Of(new BoundForbidConversion(source.Value, converted.Value, occurring)).With(problems);
            }

            if (relation != null)
            {
                var declaration = All(tested, where.TryGet(out var around) ? around : (BoundPredicate?)null);
                if (CheckCanRelate(declaration, relation) is { } cannot)
                {
                    problems.Add(cannot);
                }

                var requiredTarget = relatedType.Value is BoundSymbolPredicate single ? ReferenceBinder.Display(single.Reference) : Written(Unparenthesized(relation.Operand!));
                return Bound<BoundEffect>.Of(new BoundRequireRelation(relation.Relation, relatedType.Value, requiredTarget, declaration, variables.Names, variables.Bindings)).With(problems);
            }

            if (attached != null)
            {
                // An attached occurrence gets no allowance for matching its own conditions: the
                // declaration carrying it always does.
                var declaration = restrict
                    ? All(tested, new BoundNotPredicate(new BoundInPredicate(allowed.Value)))
                    : All(tested, where.TryGet(out var located) ? located : (BoundPredicate?)null);
                if ((keyword != null || glob.HasValue) && CheckCanCarry(declaration, keyword, attachedSpan) is { } cannot)
                {
                    problems.Add(cannot);
                }

                BoundEffect named = shape.TryGet(out var name) ? (require ? new BoundRequireName(name, declaration) : new BoundForbidName(name, declaration))
                    : glob.TryGet(out var fileGlob) ? (require ? new BoundRequireFile(fileGlob, declaration) : new BoundForbidFile(fileGlob, declaration))
                    : (require, keyword) switch
                    {
                        (true, null) => new BoundRequireAttribute(attributeType.Value, declaration),
                        (true, _) => new BoundRequireModifier(keyword, declaration),
                        (false, null) => new BoundForbidAttribute(attributeType.Value, declaration),
                        (false, _) => new BoundForbidModifier(keyword, declaration),
                    };
                return Bound<BoundEffect>.Of(named).With(problems);
            }

            // A reference is allowed where `to` holds, and where its own conditions hold around
            // it, so infrastructure may use infrastructure.
            var target = restrict
                ? All(tested, new BoundNotPredicate(new BoundInPredicate(new BoundOrPredicate(ImmutableArray.Create(allowed.Value, tested)))))
                : All(tested, where.TryGet(out var reached) ? reached : (BoundPredicate?)null);
            return Bound<BoundEffect>.Of(new BoundForbidUse(target)).With(problems).With(UnnamedCustomWarnings(target));
        }

        /// <summary>
        /// The effect's type variables. A `require implements X` or `require derives X` binds them
        /// in the top-level `implements N` and `derives N` conditions of its `when`, where N is one
        /// name, and X uses them; X may use only variables a condition binds. A variable anywhere
        /// else is NOSFY002, as is one inside another type argument.
        /// </summary>
        /// <param name="occurrence">The conditions on the occurrence's lines.</param>
        /// <param name="relationIndex">Where the relation that is the occurrence is among <paramref name="occurrence"/>; -1 for none.</param>
        private (List<Problem> Problems, ImmutableArray<string> Names, ImmutableArray<BoundTypeBinding> Bindings) BindVariables(
            string verb, List<ConditionBinder.Segment> occurrence, int relationIndex, RelationFactor? relation, ImmutableArray<ConditionBinder.Segment> when, ImmutableArray<ConditionBinder.Segment> place)
        {
            var problems = new List<Problem>();
            var names = new List<string>();
            var bindings = new List<BoundTypeBinding>();
            var all = occurrence.Concat(when).Concat(place).ToList();
            var uses = all.Select(segment => TypeVariables.In(NodesOf(segment))).ToList();

            // A line that didn't parse has its error, and may hold what binds a variable.
            if (uses.All(u => u.Count == 0) || all.Any(segment => segment is ConditionBinder.Unread))
            {
                return (problems, ImmutableArray<string>.Empty, ImmutableArray<BoundTypeBinding>.Empty);
            }

            if (verb != "require" || relation == null)
            {
                problems.AddRange(TypeVariables.NotHere(uses.SelectMany(u => u), verb != "require"
                    ? $"A type variable in a '{verb}'"
                    : "A type variable in a 'require' whose occurrence isn't 'implements' or 'derives'"));
                return (problems, ImmutableArray<string>.Empty, ImmutableArray<BoundTypeBinding>.Empty);
            }

            // Each name a condition mentions, bound or not, so a condition that can't bind isn't
            // reported again at the occurrence. The occurrence's other lines have their error.
            var mentioned = new HashSet<string>(uses.Where((_, i) => i != relationIndex).SelectMany(u => u).Select(use => use.Name));
            for (var i = occurrence.Count; i < all.Count; i++)
            {
                var here = uses[i];
                if (here.Count == 0)
                {
                    continue;
                }

                if (i >= occurrence.Count + when.Length)
                {
                    problems.AddRange(TypeVariables.NotHere(here, "A type variable under 'in' or 'to'"));
                    continue;
                }

                var factor = all[i] is NosfyGrammar.FactorSyntax f ? Unwrapped(f) : null;
                var binding = factor != null && ConditionBinder.RelationOf(factor) is { Operand: { } operand } found && NameOf(operand) is { } name ? (found.Relation, Name: name) : default;
                if (binding.Name != null)
                {
                    var nested = here.Select(TypeVariables.Nested).OfType<Problem>().ToList();
                    problems.AddRange(nested);
                    if (nested.Count == 0 && !here.Any(use => use.ReportedElsewhere)
                        && References.BindSymbol(binding.Name.PatternParts.Select(p => p.Choice?.Value).OfType<NosfyGrammar.NamePartSyntax>().ToList(), binding.Name.Node.Span).TryGetWithoutErrors(out var reference)
                        && reference is BoundSymbolPredicate symbol)
                    {
                        bindings.Add(new BoundTypeBinding(binding.Relation, symbol.Reference));
                        names.AddRange(here.Select(use => use.Name).Where(n => !names.Contains(n)));
                    }

                    continue;
                }

                var inside = all[i] is NosfyGrammar.OrExprSyntax
                    || factor?.Choice?.Value is NosfyGrammar.NotFactorSyntax
                    || factor?.Choice?.Value is NosfyGrammar.PrimarySyntax { Choice.Value: NosfyGrammar.EitherPrimarySyntax or NosfyGrammar.NeitherPrimarySyntax or NosfyGrammar.ImplementsPrimarySyntax or NosfyGrammar.DerivesPrimarySyntax };
                problems.AddRange(TypeVariables.NotHere(here, inside
                    ? "A type variable inside 'or', 'either', 'not' or 'neither' under 'when'"
                    : "A type variable in a condition other than 'implements' or 'derives'"));
            }

            if (relationIndex >= 0)
            {
                foreach (var use in uses[relationIndex].Where(use => !use.ReportedElsewhere))
                {
                    if (TypeVariables.Nested(use) is { } nested)
                    {
                        problems.Add(nested);
                    }
                    else if (!mentioned.Contains(use.Name))
                    {
                        problems.Add(Error(use.Span, $"Nothing binds '{use.Name}'; bind it in an 'implements' or 'derives' condition under 'when', as in 'when class implements IValidator<{use.Name}>', or write '_' for any type"));
                    }
                }
            }

            return (problems, names.ToImmutableArray(), bindings.ToImmutableArray());
        }

        /// <summary>The nodes of a condition, for its type variables.</summary>
        private static IEnumerable<NosfyGrammar.Node?> NodesOf(ConditionBinder.Segment segment) => segment switch
        {
            NosfyGrammar.FactorSyntax factor => new[] { factor.Node },
            NosfyGrammar.OrExprSyntax or => new[] { or.Node },
            ConditionBinder.ConversionSegment conversion => new[] { conversion.Source?.Node, conversion.Conversion.Node },
            _ => Array.Empty<NosfyGrammar.Node?>(),
        };

        /// <summary>A factor without the parentheses around it, when they hold it alone.</summary>
        private static NosfyGrammar.FactorSyntax Unwrapped(NosfyGrammar.FactorSyntax factor) =>
            factor.Choice?.Value is NosfyGrammar.PrimarySyntax { Choice.Value: NosfyGrammar.ParenthesizedPrimarySyntax { Line: { Conversion: null, Locate: null, OrExpr: { Terms: { Count: 1 } terms } } } }
                && terms[0].Factors is { Count: 1 } single
                ? Unwrapped(single[0])
                : factor;

        /// <summary>The one name a relation's operand is, parentheses aside; null for any other operand.</summary>
        private static NosfyGrammar.PatternSyntax? NameOf(NosfyGrammar.FactorSyntax operand) =>
            Unwrapped(operand).Choice?.Value is NosfyGrammar.PrimarySyntax { Choice.Value: NosfyGrammar.PatternSyntax { HasWildcards: false } pattern } ? pattern : null;

        /// <summary>
        /// A modifier occurrence whose declarations can't spell the keyword, as far as their
        /// kinds tell: `require modifier sealed` on namespaces could never report.
        /// </summary>
        /// <param name="keyword">The modifier; null for a `file` occurrence, which only types carry.</param>
        private Problem? CheckCanCarry(BoundPredicate declaration, string? keyword, TextSpan span)
        {
            var kinds = DeclarationKindsOf.Of(declaration, name => Selectors.ConditionOf(name));
            if (keyword == null)
            {
                return (kinds & DeclarationKinds.Type) == 0
                    ? Error(span, $"This rule's declarations are {DeclarationKindsOf.Describe(kinds)}, and 'file' checks the documents that top-level types are declared in, so it would never report")
                    : null;
            }

            var spelling = DeclarationKindsOf.Spelling(keyword);
            return (kinds & spelling) == 0
                ? Error(span, $"This rule's declarations are {DeclarationKindsOf.Describe(kinds)}, which can't be '{keyword}', so it would never report; 'modifier {keyword}' goes on {DeclarationKindsOf.Describe(spelling)}")
                : null;
        }

        /// <summary>
        /// A `require implements` or `require derives` whose declarations, as far as their kinds
        /// tell, can't implement an interface or have a base class, so it could never report.
        /// </summary>
        private Problem? CheckCanRelate(BoundPredicate declaration, RelationFactor relation)
        {
            var kinds = DeclarationKindsOf.Of(declaration, name => Selectors.ConditionOf(name));
            var related = relation.Relation == BoundRelation.Implements ? DeclarationKinds.Class | DeclarationKinds.Struct | DeclarationKinds.Interface : DeclarationKinds.Class;
            var can = relation.Relation == BoundRelation.Implements ? "implement an interface" : "derive from a class";
            return (kinds & related) == 0
                ? Error(relation.Node.Span, $"This rule's declarations are {DeclarationKindsOf.Describe(kinds)}, which can't {can}, so it would never report; 'require {relation.Keyword}' goes on {DeclarationKindsOf.Describe(related)}")
                : null;
        }

        /// <summary>A condition as written, its tokens spaced as in C#, as in "Contoso.IHandler<_, _> or Contoso.IHandler<_>".</summary>
        private static string Written(NosfyGrammar.Node node)
        {
            var text = new System.Text.StringBuilder();
            string? previous = null;
            foreach (var leaf in Leaves(node))
            {
                var token = leaf.Token.Text;
                if (token.Length == 0)
                {
                    continue;
                }

                if (previous != null && previous is not ("." or "<" or "(") && token is not ("." or "<" or ">" or "," or ")"))
                {
                    text.Append(' ');
                }

                text.Append(token);
                previous = token;
            }

            return text.ToString();
        }

        /// <summary>A relation's operand without the parentheses around it, if any.</summary>
        private static NosfyGrammar.Node Unparenthesized(NosfyGrammar.FactorSyntax operand) =>
            operand.Choice?.Value is NosfyGrammar.PrimarySyntax primary && primary.Choice?.Value is NosfyGrammar.ParenthesizedPrimarySyntax { Line: { } line }
                ? line.Node
                : operand.Node;

        /// <summary>
        /// A warning for each `custom` that the target of a reference occurrence calls with
        /// nothing beside it naming a type or member. The analyzer can't tell which names such a
        /// target matches, so it binds every name in the code and calls the method on each
        /// reference. A `custom` reached through a selector is reported at the selector's
        /// reference.
        /// </summary>
        private IReadOnlyList<Problem> UnnamedCustomWarnings(BoundPredicate target) =>
            UnnamedCustoms(target, null, new HashSet<string>())
                .Select(found =>
                {
                    var (custom, through) = found;
                    var place = through == null ? $"'custom {custom.Method}'" : $"'custom {custom.Method}' in selector {through.Name}";
                    return Warning(
                        NosfyDiagnostics.UnconstrainedCustom,
                        through?.Span ?? custom.Span,
                        $"{place} runs on every reference in the project. Refine the selection to reduce calls to the custom method.");
                })
                .ToList();

        /// <summary>The `custom` tests in <paramref name="condition"/> that no name narrows, each with the outermost selector it is reached through.</summary>
        private IEnumerable<(BoundCustomPredicate Custom, BoundSelectorPredicate? Through)> UnnamedCustoms(BoundPredicate condition, BoundSelectorPredicate? through, HashSet<string> seen) => condition switch
        {
            BoundCustomPredicate custom => new[] { (custom, through) },

            // The operands of an AND are tested in order, but any one that names its symbols
            // lets the analyzer skip every other name.
            BoundAndPredicate and => and.Operands.Any(o => NamesItsSymbols(o, new HashSet<string>()))
                ? Enumerable.Empty<(BoundCustomPredicate, BoundSelectorPredicate?)>()
                : and.Operands.SelectMany(o => UnnamedCustoms(o, through, seen)).ToList(),
            BoundOrPredicate or => or.Operands.SelectMany(o => UnnamedCustoms(o, through, seen)).ToList(),
            BoundNotPredicate not => UnnamedCustoms(not.Operand, through, seen),
            BoundInPredicate @in => UnnamedCustoms(@in.Operand, through, seen),
            BoundRelationPredicate relation => UnnamedCustoms(relation.Operand, through, seen),
            BoundViaPredicate via => UnnamedCustoms(via.Method, through, seen),
            BoundSelectorPredicate selector => seen.Add(selector.Name) && Selectors.ConditionOf(selector.Name) is { } selected
                ? UnnamedCustoms(selected, through ?? selector, seen)
                : Enumerable.Empty<(BoundCustomPredicate, BoundSelectorPredicate?)>(),
            _ => Enumerable.Empty<(BoundCustomPredicate, BoundSelectorPredicate?)>(),
        };

        /// <summary>
        /// Whether <paramref name="condition"/> matches only symbols it names: a type or member, a
        /// pattern with a name in it, all of the operands of an `or`, or any operand of an AND.
        /// </summary>
        private bool NamesItsSymbols(BoundPredicate condition, HashSet<string> seen) => condition switch
        {
            BoundSymbolPredicate => true,
            BoundGlobPredicate glob => glob.Parts.Any(p => p != "*" && p != "**"),
            BoundAndPredicate and => and.Operands.Any(o => NamesItsSymbols(o, seen)),
            BoundOrPredicate or => or.Operands.All(o => NamesItsSymbols(o, seen)),
            BoundSelectorPredicate selector => seen.Add(selector.Name) && Selectors.ConditionOf(selector.Name) is { } selected && NamesItsSymbols(selected, seen),
            _ => false,
        };

        /// <summary>The conditions that are there, joined by AND: `any` for none, the condition itself for one.</summary>
        private static BoundPredicate All(params BoundPredicate?[] conditions)
        {
            var present = conditions
                .Where(c => c.HasValue)
                .SelectMany(c => c!.Value is BoundAndPredicate and ? and.Operands : ImmutableArray.Create(c.Value))
                .ToImmutableArray();
            return present.Length switch
            {
                0 => new BoundKeywordPredicate("any"),
                1 => present[0],
                _ => new BoundAndPredicate(present),
            };
        }
    }
}
