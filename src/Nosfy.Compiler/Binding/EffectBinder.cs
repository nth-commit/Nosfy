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
    /// Binds an effect: its verb, its occurrence, and the clauses under it. The tests bind in
    /// <see cref="ConditionBinder"/>.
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
            BoundForbidValue => "values",
            BoundForbidNameof => "nameof expressions",
            BoundForbidStringContent => "lines of string content",
            BoundForbidBase => "the base types declarations have",
            BoundCounterpart { Require: true } => "declarations without a counterpart",
            BoundForbidMultiple => "declarations that share a group",
            BoundCounterpart => "counterparts",
            BoundForbidAttribute => "attributes",
            BoundForbidModifier => "modifiers",
            BoundRequireModifier or BoundRequireAttribute or BoundRequireRelation => "declarations that lack something",
            BoundForbidName or BoundRequireName => "names",
            BoundForbidFile or BoundRequireFile => "files",
            BoundDeclaredType { Returns: false } => "the types declarations hold",
            BoundDeclaredType => "the types declarations return",
        };

        /// <summary>What an occurrence is, for messages: "a reference", "a conversion", or the part a declaration owns.</summary>
        public static string Describe(NosfyGrammar.OccurrenceSyntax occurrence) => occurrence.Choice?.Value switch
        {
            NosfyGrammar.ReferenceOccurrenceOccurrenceSyntax => "a reference",
            NosfyGrammar.ConversionOccurrenceOccurrenceSyntax => "a conversion",
            NosfyGrammar.PartSyntax { Choice.Value: NosfyGrammar.NamePartPartSyntax } => "a name",
            NosfyGrammar.PartSyntax { Choice.Value: NosfyGrammar.ModifierPartPartSyntax } => "a modifier",
            NosfyGrammar.PartSyntax { Choice.Value: NosfyGrammar.AccessPartPartSyntax } => "an accessibility",
            NosfyGrammar.PartSyntax { Choice.Value: NosfyGrammar.AttributePartPartSyntax } => "an attribute",
            NosfyGrammar.PartSyntax { Choice.Value: NosfyGrammar.FilePartPartSyntax } => "a file",
            NosfyGrammar.PartSyntax { Choice.Value: NosfyGrammar.BasePartPartSyntax } => "a base type",
            NosfyGrammar.PartSyntax { Choice.Value: NosfyGrammar.TypePartPartSyntax } => "a declaration's type",
            NosfyGrammar.PartSyntax { Choice.Value: NosfyGrammar.ReturnPartPartSyntax } => "a return type",
            NosfyGrammar.ValueOccurrenceOccurrenceSyntax => "a value",
            NosfyGrammar.NameofOccurrenceOccurrenceSyntax => "a nameof",
            NosfyGrammar.StringContentOccurrenceOccurrenceSyntax => "a line of string content",
            NosfyGrammar.CounterpartOccurrenceOccurrenceSyntax => "a counterpart",
            NosfyGrammar.MultipleOccurrenceOccurrenceSyntax => "a declaration among several",
            _ => "an occurrence",
        };

        /// <summary>
        /// Binds an effect. The occurrence is on the verb's line. The lines under it are clauses:
        /// `on`, `inside`, `not inside`, `via` and `not via` name which declarations, each refined
        /// by the `where` lines indented under it, and an unindented `where`, after them, filters
        /// the effect's main subject. `on` lines are alternatives. A `reference` or `conversion` is
        /// tested on its line and by its unindented `where` lines, and where it is written by
        /// `inside` and `via`. A part a declaration owns, such as a modifier, is tested through its
        /// declaration: `on` tests the declaration, and `inside` the declarations around it. A
        /// `require` takes a part, and reports each declaration `on` matches that lacks it.
        /// </summary>
        public Bound<BoundEffect> BindEffect(NosfyGrammar.EffectSyntax effect)
        {
            var verbToken = effect.Verb;
            var require = effect.Kind == NosfyGrammar.EffectKind.Require;
            var problems = new List<Problem>();
            var broken = false;

            // A line that didn't parse has its error already.
            var occurrence = effect.Occurrence;
            var places = new List<NosfyGrammar.PlaceClauseClauseSyntax>();
            var wheres = new List<NosfyGrammar.WhereSyntax>();
            var bys = new List<NosfyGrammar.ByClauseClauseSyntax>();
            foreach (var line in effect.Lines)
            {
                switch (line.Value)
                {
                    case NosfyGrammar.ClauseSyntax read when Failed(read.Node) || read.Node.ErrorAtEnd() != null:
                        broken = true;
                        break;
                    case NosfyGrammar.ClauseSyntax { Choice.Value: NosfyGrammar.PlaceClauseClauseSyntax place }:
                        places.Add(place);
                        break;
                    case NosfyGrammar.ClauseSyntax { Choice.Value: NosfyGrammar.WhereSyntax where }:
                        wheres.Add(where);
                        break;
                    case NosfyGrammar.ClauseSyntax { Choice.Value: NosfyGrammar.ByClauseClauseSyntax by }:
                        bys.Add(by);
                        break;
                    default:
                        broken = true;
                        break;
                }
            }

            if (occurrence == null)
            {
                return broken || Failed(effect.Node)
                    ? Fail<BoundEffect>(problems)
                    : Fail<BoundEffect>(SyntaxError(verbToken.Span, require
                        ? "A 'require' needs the part each declaration must have, as in 'require modifier sealed', with 'on class' under it"
                        : "A 'forbid' needs what it forbids, as in 'forbid reference System.Console'; to forbid every reference in a place, write 'forbid reference any' with 'inside Contoso.Domain' under it"));
            }

            if (broken || Failed(occurrence.Node))
            {
                return Fail<BoundEffect>(problems);
            }

            // An unindented 'where' comes after the clauses.
            foreach (var where in wheres.Where(w => places.Any(p => p.Node.Span.Start > w.Node.Span.Start)))
            {
                problems.Add(Error(Head(where.Node), "An unindented 'where' comes after the clauses; to filter one clause, indent it under that clause"));
            }

            foreach (var on in places.Where(p => p.Not && p.ClauseWord == NosfyGrammar.ClauseWord.On))
            {
                problems.Add(Error(Head(on.Node), $"'on' lines are alternatives, so 'not' can't go before one; write 'not where is={(on.Subjects is { } subjects ? Written(subjects.Node).Replace(" or ", "|") : "D")}'"));
            }

            // `by` groups the declarations of a `forbid multiple`, and nothing else.
            if (occurrence.Choice?.Value is not NosfyGrammar.MultipleOccurrenceOccurrenceSyntax)
            {
                problems.AddRange(bys.Select(by => Error(Head(by.Node), "'by' groups the declarations of a 'forbid multiple'")));
            }

            if (problems.Count > 0)
            {
                return Fail<BoundEffect>(problems);
            }

            var clauses = new Clauses(places, wheres, bys);
            return occurrence.Choice?.Value switch
            {
                NosfyGrammar.ReferenceOccurrenceOccurrenceSyntax reference => BindReference(verbToken, require, reference, clauses, problems),
                NosfyGrammar.ConversionOccurrenceOccurrenceSyntax conversion => BindConversion(verbToken, require, conversion, clauses, problems),
                NosfyGrammar.PartSyntax part => BindPart(occurrence, verbToken, require, part, clauses, problems),
                NosfyGrammar.ValueOccurrenceOccurrenceSyntax value => BindValue(verbToken, require, value, clauses, problems),
                NosfyGrammar.NameofOccurrenceOccurrenceSyntax nameOf => BindNameof(verbToken, require, nameOf, clauses, problems),
                NosfyGrammar.StringContentOccurrenceOccurrenceSyntax content => BindStringContent(verbToken, require, content, clauses, problems),
                NosfyGrammar.CounterpartOccurrenceOccurrenceSyntax counterpart => BindCounterpart(verbToken, require, counterpart, clauses, problems),
                NosfyGrammar.MultipleOccurrenceOccurrenceSyntax multiple => BindMultiple(require, multiple, clauses, problems),
                _ => Fail<BoundEffect>(problems),
            };
        }

        /// <summary>An effect's clauses: those with a clause word, the unindented `where` lines after them, and `by` lines.</summary>
        private sealed record Clauses(List<NosfyGrammar.PlaceClauseClauseSyntax> Places, List<NosfyGrammar.WhereSyntax> Wheres, List<NosfyGrammar.ByClauseClauseSyntax> Bys)
        {
            public IEnumerable<NosfyGrammar.Node> Nodes => Places.Select(p => p.Node).Concat(Wheres.Select(w => w.Node)).Concat(Bys.Select(b => b.Node));
        }

        /// <summary>The span of a line's first words, up to and including its clause word.</summary>
        internal static TextSpan Head(NosfyGrammar.Node node)
        {
            var leaves = Leaves(node).Select(l => l.Token).Where(t => t.Span.Length > 0).ToList();
            var word = leaves.Where(t => t.Kind == TokenKind.Keyword && t.Text is "on" or "inside" or "via" or "of" or "where" or "by").DefaultIfEmpty(leaves[0]).First();
            return TextSpan.FromBounds(leaves[0].Span.Start, word.Span.End);
        }

        private static string WordOf(NosfyGrammar.PlaceClauseClauseSyntax clause) =>
            (clause.Not ? "not " : "") + clause.ClauseWord switch
            {
                NosfyGrammar.ClauseWord.On => "on",
                NosfyGrammar.ClauseWord.Inside => "inside",
                NosfyGrammar.ClauseWord.Of => "of",
                _ => "via",
            };

        /// <summary>
        /// `forbid reference C`: the reference's tests, its unindented `where` lines, and its
        /// clauses. Without C, the `where` lines alone say which references.
        /// </summary>
        private Bound<BoundEffect> BindReference(Token verb, bool require, NosfyGrammar.ReferenceOccurrenceOccurrenceSyntax reference, Clauses clauses, List<Problem> problems)
        {
            if (require)
            {
                return Fail<BoundEffect>(problems.Append(Error(FirstToken(reference.Node).Span, "A 'require' needs the part each declaration must have, such as 'modifier sealed' or 'base System.IDisposable'; to report references, write 'forbid reference …'")));
            }

            if (reference.Subjects == null && clauses.Wheres.Count == 0)
            {
                problems.Add(Error(FirstToken(reference.Node).Span, "'forbid reference' doesn't say which references; name a symbol, as in 'forbid reference System.Console', filter the symbol with an unindented 'where', or write 'any' for every reference"));
            }

            var subjects = Bound.All(Operand(reference.Subjects), line => BindSubjects(line, "reference"));
            var filters = Conditions.BindWheres(clauses.Wheres, CustomPlace.ReferenceLine);
            var places = BindPlaces(clauses.Places, "a reference", allowVia: true, allowExpression: true);
            problems.AddRange(subjects.Problems.Concat(filters.Problems).Concat(places.Problems));
            if (!subjects.HasValue || !filters.HasValue || !places.HasValue)
            {
                return Fail<BoundEffect>(problems);
            }

            var predicate = All(subjects.Value.Concat(filters.Value).Concat(places.Value).Select(p => (BoundPredicate?)p).ToArray());
            problems.AddRange(Conditions.TypeKeyProblems(predicate));
            CheckVariables(verb.Text, reference.Node, clauses, null, problems);
            return problems.HasErrors()
                ? Fail<BoundEffect>(problems)
                : Bound<BoundEffect>.Of(new BoundForbidUse(predicate)).With(problems).With(UnnamedCustomWarnings(predicate));
        }

        /// <summary>
        /// `forbid conversion C1 to C2`: a value whose type matches C1, used as a type matching C2.
        /// The unindented `where` lines filter the value's type, and the clauses test where the
        /// conversion is.
        /// </summary>
        private Bound<BoundEffect> BindConversion(Token verb, bool require, NosfyGrammar.ConversionOccurrenceOccurrenceSyntax conversion, Clauses clauses, List<Problem> problems)
        {
            if (require)
            {
                return Fail<BoundEffect>(problems.Append(Error(FirstToken(conversion.Node).Span, "A 'require' needs the part each declaration must have, such as 'modifier sealed' or 'base System.IDisposable'; to report conversions, write 'forbid conversion …'")));
            }

            var sides = conversion.Subjectses;
            if (sides.Count != 2)
            {
                return Fail<BoundEffect>(problems);
            }

            var source = BindTypes(sides[0]);
            var filters = Conditions.BindWheres(clauses.Wheres, CustomPlace.ConversionLine);
            var converted = BindTypes(sides[1]);
            var places = BindPlaces(clauses.Places, "a conversion", allowVia: true, allowExpression: true);
            problems.AddRange(source.Problems.Concat(filters.Problems).Concat(converted.Problems).Concat(places.Problems));
            if (!source.HasValue || !filters.HasValue || !converted.HasValue || !places.HasValue)
            {
                return Fail<BoundEffect>(problems);
            }

            // A conversion gets no allowance for matching its own tests: those test a type, and
            // the clauses test where the conversion is.
            var from = All(new[] { source.Value }.Concat(filters.Value).Select(p => (BoundPredicate?)p).ToArray());
            var occurring = All(new[] { from }.Concat(places.Value).Select(p => (BoundPredicate?)p).ToArray());
            problems.AddRange(Conditions.TypeKeyProblems(occurring));
            CheckVariables(verb.Text, conversion.Node, clauses, null, problems);
            return problems.HasErrors()
                ? Fail<BoundEffect>(problems)
                : Bound<BoundEffect>.Of(new BoundForbidConversion(from, converted.Value, occurring)).With(problems);
        }

        /// <summary>
        /// `forbid value C`: C is a type test, narrowed by the unindented `where` lines. Without C,
        /// those lines alone say which values. The clauses test where the value is, as they do for
        /// a conversion, so `on` is an error.
        /// </summary>
        private Bound<BoundEffect> BindValue(Token verb, bool require, NosfyGrammar.ValueOccurrenceOccurrenceSyntax value, Clauses clauses, List<Problem> problems)
        {
            if (require)
            {
                return Fail<BoundEffect>(problems.Append(Error(FirstToken(value.Node).Span, "A 'require' needs the part each declaration must have, such as 'modifier sealed' or 'base System.IDisposable'; to report values, write 'forbid value …'")));
            }

            if (value.Subjects == null && clauses.Wheres.Count == 0)
            {
                problems.Add(Error(FirstToken(value.Node).Span, "'forbid value' doesn't say which values; name their type, as in 'forbid value System.DateTime', filter the type with an unindented 'where', or write 'any' for every value"));
            }

            var type = Bound.All(Operand(value.Subjects), line => BindTypes(line, "value"));
            var filters = Conditions.BindWheres(clauses.Wheres, CustomPlace.ConversionLine);
            var places = BindPlaces(clauses.Places, "a value", allowVia: true, allowExpression: true);
            problems.AddRange(type.Problems.Concat(filters.Problems).Concat(places.Problems));
            if (!type.HasValue || !filters.HasValue || !places.HasValue)
            {
                return Fail<BoundEffect>(problems);
            }

            var of = All(type.Value.Concat(filters.Value).Select(p => (BoundPredicate?)p).ToArray());
            var occurring = All(new[] { of }.Concat(places.Value).Select(p => (BoundPredicate?)p).ToArray());
            problems.AddRange(Conditions.TypeKeyProblems(occurring));
            CheckVariables(verb.Text, value.Node, clauses, null, problems);
            return problems.HasErrors()
                ? Fail<BoundEffect>(problems)
                : Bound<BoundEffect>.Of(new BoundForbidValue(of, occurring)).With(problems);
        }

        /// <summary>
        /// `forbid nameof C`: C and the unindented `where` lines test the symbol a `nameof` names,
        /// and the clauses where the `nameof` is. Without either, every `nameof` is flagged.
        /// </summary>
        private Bound<BoundEffect> BindNameof(Token verb, bool require, NosfyGrammar.NameofOccurrenceOccurrenceSyntax nameOf, Clauses clauses, List<Problem> problems)
        {
            if (require)
            {
                return Fail<BoundEffect>(problems.Append(Error(FirstToken(nameOf.Node).Span, "A 'require' needs the part each declaration must have, such as 'modifier sealed' or 'base System.IDisposable'; to report nameof expressions, write 'forbid nameof …'")));
            }

            var subjects = Bound.All(Operand(nameOf.Subjects), line => BindSubjects(line, "nameof"));
            var filters = Conditions.BindWheres(clauses.Wheres, CustomPlace.ReferenceLine);
            var places = BindPlaces(clauses.Places, "a nameof", allowVia: true, allowExpression: true);
            problems.AddRange(subjects.Problems.Concat(filters.Problems).Concat(places.Problems));
            if (!subjects.HasValue || !filters.HasValue || !places.HasValue)
            {
                return Fail<BoundEffect>(problems);
            }

            var predicate = All(subjects.Value.Concat(filters.Value).Concat(places.Value).Select(p => (BoundPredicate?)p).ToArray());
            problems.AddRange(Conditions.TypeKeyProblems(predicate));
            CheckVariables(verb.Text, nameOf.Node, clauses, null, problems);
            return problems.HasErrors()
                ? Fail<BoundEffect>(problems)
                : Bound<BoundEffect>.Of(new BoundForbidNameof(predicate)).With(problems);
        }

        /// <summary>
        /// `forbid string_content "G"`: the globs test each line of a string's contents, and the
        /// clauses where the string is. The unindented `where` lines hold only `custom=` filters,
        /// which take a StringContent.
        /// </summary>
        private Bound<BoundEffect> BindStringContent(Token verb, bool require, NosfyGrammar.StringContentOccurrenceOccurrenceSyntax content, Clauses clauses, List<Problem> problems)
        {
            var word = FirstToken(content.Node).Span;
            if (require)
            {
                return Fail<BoundEffect>(problems.Append(Error(word, "A 'require' needs the part each declaration must have, such as 'modifier sealed' or 'base System.IDisposable'; to report lines of strings, write 'forbid string_content \"G\"'")));
            }

            if (content.Literals == null && clauses.Wheres.Count == 0)
            {
                return Fail<BoundEffect>(problems.Append(Error(word, "'forbid string_content' doesn't say which lines; give a glob that a line matches, as in 'forbid string_content \"|*|\"', test each line with an unindented 'where custom=', or write \"*\" for every line")));
            }

            // Without a glob, the unindented 'where' lines alone say which lines, as for 'forbid reference'.
            var globs = new List<string>();
            if (content.Literals == null)
            {
                globs.Add("*");
            }

            foreach (var token in content.Literals?.Strings ?? [])
            {
                var glob = token.Text;
                if (glob.Trim().Length == 0)
                {
                    problems.Add(Error(token.Span, "A 'string_content' glob needs text to match, as in \"|*|\"; an empty line is never flagged"));
                }
                else if (glob.IndexOf('\n') >= 0)
                {
                    problems.Add(Error(token.Span, "A 'string_content' glob matches one line, so it holds no line break; for each line, use a 'case'"));
                }
                else
                {
                    globs.Add(glob.Trim());
                }
            }

            foreach (var where in clauses.Wheres)
            {
                if (!OnlyCustom(where.Filters))
                {
                    problems.Add(Error(Head(where.Node), "A line of string content has no symbol, so its unindented 'where' takes only 'custom=', whose method takes a StringContent"));
                }
            }

            var places = BindPlaces(clauses.Places, "a line of string content", allowVia: true, allowExpression: true);
            problems.AddRange(places.Problems);
            if (problems.HasErrors() || !places.HasValue)
            {
                return Fail<BoundEffect>(problems);
            }

            var filters = Conditions.BindWheres(clauses.Wheres, CustomPlace.StringContentLine);
            problems.AddRange(filters.Problems);
            if (!filters.HasValue)
            {
                return Fail<BoundEffect>(problems);
            }

            var predicate = All(filters.Value.Concat(places.Value).Select(p => (BoundPredicate?)p).ToArray());
            CheckVariables(verb.Text, content.Node, clauses, null, problems);
            return problems.HasErrors()
                ? Fail<BoundEffect>(problems)
                : Bound<BoundEffect>.Of(new BoundForbidStringContent(globs.ToImmutableArray(), predicate)).With(problems);

            static bool OnlyCustom(NosfyGrammar.FiltersSyntax? filters) =>
                filters != null && filters.FilterChains.All(chain => chain.Filters.All(IsCustom));

            static bool IsCustom(NosfyGrammar.FilterSyntax filter) => filter.Choice?.Value switch
            {
                NosfyGrammar.CustomFilterFilterSyntax => true,
                NosfyGrammar.NotFilterFilterSyntax { Filter: { } inner } => IsCustom(inner),
                _ => false,
            };
        }

        /// <summary>
        /// `require counterpart C` and `forbid counterpart C`: C is one type, holding one type
        /// variable as a whole type argument, which a counterpart has among its base types. The
        /// `of` line names the variable, and the `where` lines under it test the declaration of
        /// the type it binds to. The unindented `where` lines test the counterpart. No `where`
        /// line may use the variable.
        /// </summary>
        private Bound<BoundEffect> BindCounterpart(Token verb, bool require, NosfyGrammar.CounterpartOccurrenceOccurrenceSyntax counterpart, Clauses clauses, List<Problem> problems)
        {
            var word = FirstToken(counterpart.Node);
            if (counterpart.SymbolTest is not { } test)
            {
                return Fail<BoundEffect>(problems);
            }

            if (ConditionBinder.CheckSpacing(test.Node) is { } spaced)
            {
                problems.Add(spaced);
            }

            // C is one name, with the variable among its type arguments.
            string? variable = null;
            var uses = TypeVariables.In(test.Node);
            if (test.SymbolAlts.Count > 1)
            {
                problems.Add(Error(test.Node.Span, "'counterpart' takes one type a counterpart derives from or implements; for several, use a 'case' for each"));
            }
            else if (test.SymbolAlts[0].Choice?.Value is NosfyGrammar.SymbolKind)
            {
                problems.Add(Error(test.Node.Span, $"'counterpart' takes the type a counterpart derives from or implements, as in 'counterpart Contoso.View<$T>'; for its kind, write 'where is={Written(test.Node)}' unindented under the verb"));
            }
            else if (test.SymbolAlts[0].Choice?.Value is not NosfyGrammar.NameTestSyntax { Parameters: null, Pattern: { HasWildcards: false } })
            {
                problems.Add(Error(test.Node.Span, "'counterpart' takes the type a counterpart derives from or implements, by its name, as in 'counterpart Contoso.View<$T>'; it already counts the types derived from it"));
            }
            else if (uses.Count == 0)
            {
                problems.Add(Error(test.Node.Span, $"A counterpart belongs to a declaration through a type variable; write it as the type argument that names the declaration, as in 'Contoso.View<$T>', and add 'of $T' under the verb"));
            }
            else
            {
                foreach (var use in uses.Where(use => !use.ReportedElsewhere))
                {
                    if (TypeVariables.Nested(use) is { } nested)
                    {
                        problems.Add(nested);
                    }
                    else if (variable == null)
                    {
                        variable = use.Name;
                    }
                    else if (use.Name != variable)
                    {
                        problems.Add(NotSupported(use.Span, "A second type variable in a counterpart's type"));
                    }
                }
            }

            var type = Conditions.BindSymbolTest(test, ValuePlace.Type("'counterpart'"));
            problems.AddRange(type.Problems);

            // One `of` line names the variable; the clauses of other effects have no place here.
            NosfyGrammar.PlaceClauseClauseSyntax? of = null;
            foreach (var clause in clauses.Places)
            {
                var head = Head(clause.Node);
                switch (clause.ClauseWord)
                {
                    case NosfyGrammar.ClauseWord.Of when clause.Not:
                        problems.Add(Error(head, "'of' names the declaration a counterpart belongs to, so 'not' can't go before it; to leave declarations out, write 'not where' under it"));
                        break;
                    case NosfyGrammar.ClauseWord.Of when of != null:
                        problems.Add(Error(head, "A counterpart belongs to one declaration, so it has one 'of' line; put its filters in the 'where' lines under it"));
                        break;
                    case NosfyGrammar.ClauseWord.Of:
                        of = clause;
                        break;
                    case NosfyGrammar.ClauseWord.On:
                        problems.Add(Error(head, "'on' names the declaration that owns a part, such as a modifier; a counterpart's declaration is named with 'of $T', and the counterpart is filtered by an unindented 'where'"));
                        break;
                    default:
                        problems.Add(Error(head, $"'{WordOf(clause)}' tests where an occurrence is written, and a counterpart is a declaration; filter it with an unindented 'where', and the declaration it belongs to with the 'where' lines under 'of $T'"));
                        break;
                }
            }

            if (of == null && clauses.Places.All(c => c.ClauseWord != NosfyGrammar.ClauseWord.Of))
            {
                problems.Add(Error(verb.Span, $"A counterpart is of a declaration; add 'of {variable ?? "$T"}' under the verb to say which, with 'where' lines under it that filter the declaration"));
            }
            else if (of?.Subjects is { } subjects
                && !(subjects.SymbolTests is { Count: 1 } single && single[0].SymbolAlts is { Count: 1 } alts && alts[0].Choice?.Value is NosfyGrammar.VariableSymbolSymbolAltSyntax { Identifier: { } name } && (variable == null || "$" + name.Text == variable)))
            {
                problems.Add(Error(subjects.Node.Span, $"'of' takes the type variable the counterpart's type holds, as in 'of {variable ?? "$T"}'; filter the declaration with 'where' lines under it, as in 'where is={Written(subjects.Node).Replace(" or ", "|")}'"));
            }

            // No `where` line may use the variable yet.
            var filterLines = clauses.Wheres.Select(w => w.Node)
                .Concat((of?.WhereBlock?.Lines ?? Array.Empty<NosfyGrammar.WhereBlockLine>()).Select(line => line.Value).OfType<NosfyGrammar.WhereSyntax>().Select(w => w.Node));
            problems.AddRange(TypeVariables.NotHere(TypeVariables.In(filterLines), "A type variable in a counterpart's 'where'"));

            var lines = of?.WhereBlock?.Lines ?? Array.Empty<NosfyGrammar.WhereBlockLine>();
            var owner = lines.Any(line => line.Value is not NosfyGrammar.WhereSyntax)
                ? Bound<ImmutableArray<BoundPredicate>>.Failed
                : Conditions.BindWheres(lines.Select(line => ((NosfyGrammar.WhereSyntax)line.Value!, CustomPlace.On)));
            var filters = Conditions.BindWheres(clauses.Wheres, CustomPlace.PartOwner);
            problems.AddRange(owner.Problems.Concat(filters.Problems));
            if (!type.HasValue || !owner.HasValue || !filters.HasValue || variable == null || problems.HasErrors())
            {
                return Fail<BoundEffect>(problems);
            }

            if (type.Value is not BoundSymbolPredicate symbol)
            {
                return Fail<BoundEffect>(problems.Append(Error(test.Node.Span, "'counterpart' takes one type, by its name, as in 'counterpart Contoso.View<$T>'")));
            }

            var counterparts = All(filters.Value.Select(p => (BoundPredicate?)p).ToArray());
            var declarations = All(owner.Value.Select(p => (BoundPredicate?)p).ToArray());
            problems.AddRange(Conditions.TypeKeyProblems(counterparts));
            problems.AddRange(Conditions.TypeKeyProblems(declarations));
            return problems.HasErrors()
                ? Fail<BoundEffect>(problems)
                : Bound<BoundEffect>.Of(new BoundCounterpart(require, variable, symbol.Reference, Written(test.Node), type.Value, counterparts, declarations)).With(problems);
        }

        /// <summary>
        /// `forbid multiple D`: D tests declarations, as `on` does, and the unindented `where` lines
        /// filter them. `by base=C` groups them by the types C's variables bind to, and `by P` by
        /// the constant value of the property P. Without `by`, the assembly is one group.
        /// </summary>
        private Bound<BoundEffect> BindMultiple(bool require, NosfyGrammar.MultipleOccurrenceOccurrenceSyntax multiple, Clauses clauses, List<Problem> problems)
        {
            var word = FirstToken(multiple.Node);
            if (require)
            {
                return Fail<BoundEffect>(problems.Append(Error(word.Span, "'multiple' goes with 'forbid'; to require at least one, use 'require counterpart'")));
            }

            if (multiple.SymbolTest is not { } test)
            {
                return Fail<BoundEffect>(problems);
            }

            if (ConditionBinder.CheckSpacing(test.Node) is { } spaced)
            {
                problems.Add(spaced);
            }

            foreach (var clause in clauses.Places)
            {
                problems.Add(Error(Head(clause.Node), $"'multiple' counts the declarations its operand names, so it takes no '{WordOf(clause)}' line; filter them with 'where'"));
            }

            foreach (var extra in clauses.Bys.Skip(1))
            {
                problems.Add(Error(Head(extra.Node), "A 'forbid multiple' has one 'by' line; put every variable in its test"));
            }

            // `by` binds the type variables; nothing else may use them.
            problems.AddRange(TypeVariables.NotHere(TypeVariables.In(test.Node), "A type variable in the operand of 'multiple'"));
            problems.AddRange(TypeVariables.NotHere(TypeVariables.In(clauses.Wheres.Select(w => (NosfyGrammar.Node?)w.Node)), "A type variable in a 'where' line of 'forbid multiple'"));

            BoundPredicate? keyType = null;
            string? keyReference = null;
            var variables = ImmutableArray<string>.Empty;
            string? property = null;
            var propertySpan = default(TextSpan);
            if (clauses.Bys.FirstOrDefault() is { Filter: { } filter } by)
            {
                const string Takes = "'by' takes a test with type variables, as in 'by base=Contoso.IHandler<$T, _>', or a property's name, as in 'by JobType' or 'by Config.Key'";
                var uses = TypeVariables.In(filter.Node);
                switch (filter.Choice?.Value)
                {
                    case NosfyGrammar.NameTestSyntax { Parameters: null, Pattern: { PatternParts: { Count: 1 } parts } }
                        when parts[0].Choice is NosfyGrammar.NamePartSyntax { Identifier: { } single, GenericSuffix: null } && single.Text != "_":
                        if (Session.Facts.Selectors.ByName.ContainsKey(single.Text))
                        {
                            problems.Add(Error(filter.Node.Span, "'by' groups by the type variables in its test, as in 'by base=Contoso.IHandler<$T, _>'; without them, leave out 'by'"));
                        }
                        else
                        {
                            property = single.Text;
                            propertySpan = single.Span;
                        }

                        break;
                    // `by P.Q`: Q's value in the object P's declaration builds.
                    case NosfyGrammar.NameTestSyntax { Parameters: null, Pattern: { PatternParts: { Count: > 1 } path } pattern }
                        when path.All(part => part.Choice is NosfyGrammar.NamePartSyntax { Identifier: { } name, GenericSuffix: null } && name.Text != "_"):
                        if (path.Count > 2)
                        {
                            problems.Add(Error(filter.Node.Span, "'by' takes a property, as in 'by JobType', or a property and one property of the object it builds, as in 'by Config.Key'"));
                        }
                        else
                        {
                            property = string.Join(".", path.Select(part => part.Choice is NosfyGrammar.NamePartSyntax { Identifier: { } name } ? name.Text : ""));
                            propertySpan = pattern.Node.Span;
                        }

                        break;
                    case NosfyGrammar.BaseFilterFilterSyntax { SymbolTest: { } baseTest } when uses.Count == 0:
                        problems.Add(Error(filter.Node.Span, "'by' groups by the type variables in its test, as in 'by base=Contoso.IHandler<$T, _>'; without them, leave out 'by'"));
                        break;
                    case NosfyGrammar.BaseFilterFilterSyntax { SymbolTest: { } baseTest }
                        when baseTest.SymbolAlts.Count == 1 && baseTest.SymbolAlts[0].Choice?.Value is NosfyGrammar.NameTestSyntax { Parameters: null, Pattern: { HasWildcards: false } }:
                    {
                        var names = new List<string>();
                        foreach (var use in uses.Where(use => !use.ReportedElsewhere))
                        {
                            if (TypeVariables.Nested(use) is { } nested)
                            {
                                problems.Add(nested);
                            }
                            else if (!names.Contains(use.Name))
                            {
                                names.Add(use.Name);
                            }
                        }

                        var type = Conditions.BindSymbolTest(baseTest, ValuePlace.Type("'by'"));
                        problems.AddRange(type.Problems);
                        if (type.HasValue && type.Value is BoundSymbolPredicate symbol)
                        {
                            keyType = type.Value;
                            keyReference = symbol.Reference;
                            variables = names.ToImmutableArray();
                        }
                        else if (type.HasValue)
                        {
                            problems.Add(Error(baseTest.Node.Span, Takes));
                        }

                        break;
                    }

                    default:
                        problems.Add(Error(filter.Node.Span, Takes));
                        break;
                }
            }
            else if (clauses.Wheres.Count == 0 && test.SymbolAlts.All(alt => alt.Choice?.Value is NosfyGrammar.SymbolKind))
            {
                var kind = test.SymbolAlts.Count == 1 ? Written(test.Node) : "declaration";
                var kinds = kind.EndsWith("s", StringComparison.Ordinal) ? kind + "es" : kind + "s";
                problems.Add(Error(test.Node.Span, $"This counts every {kind} in the assembly, so it reports any second {kind}; say which {kinds} count with 'where', or group them with 'by'"));
            }

            var operand = Conditions.BindSymbolTest(test, ValuePlace.Symbol("multiple"));
            var filters = Conditions.BindWheres(clauses.Wheres, CustomPlace.On);
            problems.AddRange(operand.Problems.Concat(filters.Problems));
            if (!operand.HasValue || !filters.HasValue || problems.HasErrors())
            {
                return Fail<BoundEffect>(problems);
            }

            var declaration = All(new[] { operand.Value }.Concat(filters.Value).Select(p => (BoundPredicate?)p).ToArray());
            problems.AddRange(Conditions.TypeKeyProblems(declaration));
            return problems.HasErrors()
                ? Fail<BoundEffect>(problems)
                : Bound<BoundEffect>.Of(new BoundForbidMultiple(declaration!, keyType, keyReference, variables, property, propertySpan)).With(problems);
        }

        /// <summary>
        /// An error for alternatives joined by `or` on an occurrence's or clause's line, where `|`
        /// joins them and `or` joins filters; null when there is no `or`.
        /// </summary>
        private Problem? OrBetweenSubjects(NosfyGrammar.SubjectsSyntax subjects) =>
            subjects.SymbolTests.Count > 1
                ? Error(TextSpan.FromBounds(subjects.SymbolTests[0].Node.Span.Start, subjects.SymbolTests[subjects.SymbolTests.Count - 1].Node.Span.End),
                    $"On this line, alternatives are joined with '|', and 'or' joins filters after 'where'; write '{string.Join("|", subjects.SymbolTests.Select(t => Written(t.Node)))}'")
                : null;

        /// <summary>The operand on an occurrence's line, or none where the line leaves it out.</summary>
        private static IReadOnlyList<NosfyGrammar.SubjectsSyntax> Operand(NosfyGrammar.SubjectsSyntax? subjects) =>
            subjects == null ? Array.Empty<NosfyGrammar.SubjectsSyntax>() : new[] { subjects };

        /// <summary>A side of a conversion, or a value's type: a type test.</summary>
        private Bound<BoundPredicate> BindTypes(NosfyGrammar.SubjectsSyntax side, string place = "conversion") =>
            OrBetweenSubjects(side) is { } or ? Fail<BoundPredicate>(or) :
            Bound.All(side.SymbolTests, test => ConditionBinder.CheckSpacing(test.Node) is { } spaced
                    ? Fail<BoundPredicate>(spaced)
                    : Conditions.BindSymbolTest(test, ValuePlace.Type(place)))
                .Select(bound => bound.Count == 1 ? bound[0] : (BoundPredicate)new BoundOrPredicate(bound.ToImmutableArray()));

        /// <summary>
        /// A clause line's or a reference's subjects: kinds, names and selectors, as in `on class`,
        /// `inside Contoso.Domain.*` or `inside Controller`, joined by `|`. Filters go after `where`.
        /// </summary>
        /// <param name="word">The clause word, or "reference" or "nameof", for errors.</param>
        private Bound<BoundPredicate> BindSubjects(NosfyGrammar.SubjectsSyntax subjects, string word)
        {
            if (OrBetweenSubjects(subjects) is { } or)
            {
                return Fail<BoundPredicate>(or);
            }

            var problems = new List<Problem>();
            foreach (var test in subjects.SymbolTests)
            {
                if (ConditionBinder.CheckSpacing(test.Node) is { } spaced)
                {
                    problems.Add(spaced);
                }

                foreach (var alt in test.SymbolAlts)
                {
                    switch (alt.Choice?.Value)
                    {
                        case NosfyGrammar.NotSymbolSymbolAltSyntax { SymbolTest: { } negated }:
                            problems.Add(Error(alt.Node.Span, word is "inside" or "via"
                                ? $"'{word} not(…)' holds almost everywhere; for \"not {word} a D\", write 'not {word} {Written(negated.Node)}'"
                                : $"'{word}' takes a kind or a name; filters go after 'where', as in 'where not is={Written(negated.Node)}'"));
                            break;
                        case NosfyGrammar.ExpressionSymbolSymbolAltSyntax:
                            problems.Add(Error(alt.Node.Span, word is "inside" or "not inside"
                                ? $"'expression' stands alone on an '{word}' line"
                                : "'expression' is a place an occurrence can be written in, so it goes after a clause word: 'inside expression' or 'not inside expression'"));
                            break;
                    }
                }
            }

            if (problems.Count > 0)
            {
                return Fail<BoundPredicate>(problems);
            }

            return Bound.All(subjects.SymbolTests, test => Conditions.BindSymbolTest(test, ValuePlace.Symbol(word)))
                .Select(bound => bound.Count == 1 ? bound[0] : (BoundPredicate)new BoundOrPredicate(bound.ToImmutableArray()));
        }

        /// <summary>
        /// The clauses that test where a reference or conversion is: `inside`, `not inside`, `via`
        /// and `not via`, each that holds. `on` belongs to parts a declaration owns.
        /// </summary>
        private Bound<ImmutableArray<BoundPredicate>> BindPlaces(IEnumerable<NosfyGrammar.PlaceClauseClauseSyntax> clauses, string occurrence, bool allowVia, bool allowExpression) =>
            Bound.All(clauses.ToList(), clause => BindPlace(clause, occurrence, allowVia, allowExpression))
                .Select(bound => bound.ToImmutableArray());

        private Bound<BoundPredicate> BindPlace(NosfyGrammar.PlaceClauseClauseSyntax clause, string occurrence, bool allowVia, bool allowExpression)
        {
            var word = Head(clause.Node);
            if (clause.Subjects is not { } subjects)
            {
                return Bound<BoundPredicate>.Failed;
            }

            switch (clause.ClauseWord)
            {
                case NosfyGrammar.ClauseWord.On:
                    if (occurrence == "a line of string content")
                    {
                        return Fail<BoundPredicate>(Error(word, "'on' tests the declaration that owns a part, such as a modifier; a line of string content is tested by its glob, and where the string is written by 'inside', 'not inside' or 'via'"));
                    }

                    return Fail<BoundPredicate>(Error(word, occurrence is "a reference" or "a nameof"
                        ? $"'on' tests the declaration that owns a part, such as a modifier; {occurrence}'s symbol is tested on its line and by the unindented 'where' lines, and where it is written by 'inside' or 'not inside'"
                        : $"'on' tests the declaration that owns a part, such as a modifier; {occurrence}'s types are tested on its line, and where it is written by 'inside' or 'not inside'"));
                case NosfyGrammar.ClauseWord.Via when !allowVia:
                    return Fail<BoundPredicate>(Error(word, $"'via' tests what a value is passed to, so it goes with 'reference' or 'conversion', and this effect flags {occurrence}"));
                case NosfyGrammar.ClauseWord.Via:
                    var method = BindClause(clause, subjects, clause.Not ? CustomPlace.NotVia : CustomPlace.Via).Select(m => (BoundPredicate)new BoundViaPredicate(m));
                    return clause.Not ? method.Select(m => (BoundPredicate)new BoundNotPredicate(m)) : method;
                case NosfyGrammar.ClauseWord.Inside:
                    Bound<BoundPredicate> around;
                    if (subjects.SymbolTests is { Count: 1 } single && single[0].SymbolAlts is { Count: 1 } alts && alts[0].Choice?.Value is NosfyGrammar.ExpressionSymbolSymbolAltSyntax)
                    {
                        around = !allowExpression
                            ? Fail<BoundPredicate>(Error(alts[0].Node.Span, $"A declaration isn't written in an expression lambda, so '{WordOf(clause)} expression' goes with 'reference' or 'conversion', and this effect flags {occurrence}"))
                            : clause.WhereBlock != null
                            ? Fail<BoundPredicate>(Error(clause.WhereBlock.Node.Span, "'expression' is a place, not a declaration, so nothing filters it; leave out the 'where'"))
                            : Bound<BoundPredicate>.Of(BoundExpressionPredicate.Instance);
                    }
                    else
                    {
                        // The tests test declarations around the occurrence, each on its own.
                        around = BindClause(clause, subjects, clause.Not ? CustomPlace.NotInside : CustomPlace.Inside).Select(operand => (BoundPredicate)new BoundInPredicate(operand));
                    }

                    return clause.Not ? around.Select(a => (BoundPredicate)new BoundNotPredicate(a)) : around;
                case NosfyGrammar.ClauseWord.Of:
                    return Fail<BoundPredicate>(Error(word, "'of' names the declaration a counterpart belongs to, so it goes under 'require counterpart' or 'forbid counterpart'"));
                default:
                    return Bound<BoundPredicate>.Failed;
            }
        }

        /// <summary>
        /// A clause's subjects and the `where` lines indented under it, which all hold, with
        /// <paramref name="also"/>: other `where` lines that test the same declaration.
        /// </summary>
        internal Bound<BoundPredicate> BindClause(NosfyGrammar.PlaceClauseClauseSyntax clause, NosfyGrammar.SubjectsSyntax subjects, CustomPlace place, IEnumerable<(NosfyGrammar.WhereSyntax, CustomPlace)>? also = null)
        {
            var subject = BindSubjects(subjects, WordOf(clause));
            var lines = clause.WhereBlock?.Lines ?? System.Array.Empty<NosfyGrammar.WhereBlockLine>();
            var filters = lines.Any(line => line.Value is not NosfyGrammar.WhereSyntax)
                ? Bound<ImmutableArray<BoundPredicate>>.Failed
                : Conditions.BindWheres(lines.Select(line => ((NosfyGrammar.WhereSyntax)line.Value!, place)).Concat(also ?? Enumerable.Empty<(NosfyGrammar.WhereSyntax, CustomPlace)>()));
            return subject.Zip(filters, (s, f) => ConditionBinder.All(new[] { s }.Concat(f).ToImmutableArray()));
        }

        /// <summary>
        /// A part a declaration owns: a name, modifier, attribute, file or base type. `on` tests
        /// the declaration, and `inside` and `not inside` the declarations around it, the
        /// declaration itself included. An unindented `where` tests the declaration too, when
        /// `on` is the only clause word.
        /// </summary>
        private Bound<BoundEffect> BindPart(NosfyGrammar.OccurrenceSyntax occurrence, Token verb, bool require, NosfyGrammar.PartSyntax part, Clauses clauses, List<Problem> problems)
        {
            var kind = Describe(occurrence);
            var ons = clauses.Places.Where(c => c.ClauseWord == NosfyGrammar.ClauseWord.On).ToList();
            if (clauses.Wheres.Count > 0 && clauses.Places.FirstOrDefault(c => c.ClauseWord != NosfyGrammar.ClauseWord.On) is { } other)
            {
                problems.Add(Error(Head(clauses.Wheres[0].Node), ons.Count > 0
                    ? $"This 'where' could filter the 'on' or the '{WordOf(other)}'; indent it under the clause it filters"
                    : $"This 'where' could filter the declaration or the '{WordOf(other)}'; to filter the declaration, write an 'on' line with its kind, as in 'on class', and indent the 'where' under it or keep it last"));
            }

            // With one `on`, the unindented `where` lines test its declaration, so they bind with the `where` lines under it.
            var joined = ons.Count == 1;
            var declaration = Bound.All(ons, on => on.Subjects is { } subjects
                ? BindClause(on, subjects, CustomPlace.On, joined ? clauses.Wheres.Select(w => (w, CustomPlace.PartOwner)) : null)
                : Bound<BoundPredicate>.Failed);
            var filters = joined ? Bound<ImmutableArray<BoundPredicate>>.Of(ImmutableArray<BoundPredicate>.Empty) : Conditions.BindWheres(clauses.Wheres, CustomPlace.PartOwner);
            var places = BindPlaces(clauses.Places.Where(c => c.ClauseWord != NosfyGrammar.ClauseWord.On), kind, allowVia: false, allowExpression: false);
            problems.AddRange(declaration.Problems.Concat(filters.Problems).Concat(places.Problems));

            // A `require` reports the declarations `on` matches.
            var partSpan = part.Node.Span;
            var must = Written(part.Node);
            if (require && ons.Count == 0)
            {
                problems.Add(Error(verb.Span, $"A 'require' needs 'on' to say which declarations must have '{must}', as in 'require {must}' with 'on class' under it"));
            }

            // The value after the key is one value, as a filter's is; the key's space doesn't count.
            if (part.Choice?.Value is not NosfyGrammar.NamePartPartSyntax && part.Node.Children.OfType<NosfyGrammar.Node>().LastOrDefault() is { } value
                && ConditionBinder.CheckSpacing(value) is { } spaced)
            {
                problems.Add(spaced);
            }

            if (!declaration.HasValue || !filters.HasValue || !places.HasValue || problems.HasErrors())
            {
                return Fail<BoundEffect>(problems);
            }

            // `on` lines are alternatives.
            var owner = declaration.Value.Count switch
            {
                0 => (BoundPredicate?)null,
                1 => declaration.Value[0],
                _ => new BoundOrPredicate(declaration.Value.ToImmutableArray()),
            };
            var declared = All(new[] { owner }.Concat(filters.Value.Concat(places.Value).Select(p => (BoundPredicate?)p)).ToArray());
            if (Conditions.TypeKeyProblems(declared) is { Count: > 0 } typeKeys)
            {
                return Fail<BoundEffect>(problems.Concat(typeKeys));
            }

            switch (part.Choice?.Value)
            {
                case NosfyGrammar.NamePartPartSyntax name:
                {
                    var facets = name.Facets.Select(NameBinder.Of).ToList();
                    if (require && facets.FirstOrDefault(f => f.Name == "name_word") is { } word)
                    {
                        return Fail<BoundEffect>(problems.Append(Error(word.Node.Span, "A 'require' with 'name_word=' can't say which name would satisfy it; require a 'name_prefix=' or 'name_suffix=', or use 'name_word=' in a 'forbid'")));
                    }

                    if (require && facets.FirstOrDefault(f => f.Name == "name") is { } whole)
                    {
                        return Fail<BoundEffect>(problems.Append(Error(whole.Node.Span, "A 'require name=' would give every declaration 'on' matches one name; use 'name=' in a 'forbid', or require a 'name_prefix=', 'name_suffix=' or 'name_case='")));
                    }

                    var shape = NameBinder.BindNameShape(facets);
                    problems.AddRange(shape.Problems);
                    CheckVariables(verb.Text, part.Node, clauses, null, problems);
                    return !shape.HasValue || problems.HasErrors() ? Fail<BoundEffect>(problems)
                        : Bound<BoundEffect>.Of(require ? new BoundRequireName(shape.Value, declared) : new BoundForbidName(shape.Value, declared)).With(problems);
                }

                case NosfyGrammar.ModifierPartPartSyntax { Modifiers: { } modifiers }:
                {
                    var keywords = ConditionBinder.KeyValuesOf(modifiers.Node, NosfyGrammar.Kind.ModifierKeyword).ToList();
                    if (keywords.Count != 1)
                    {
                        return Fail<BoundEffect>(problems.Append(Error(modifiers.Node.Span, require
                            ? "A 'require modifier' gives the one keyword each declaration must write"
                            : "A 'forbid modifier' takes one keyword; for several, use a 'case' for each")));
                    }

                    var keyword = keywords[0];
                    if (require && keyword == "const")
                    {
                        problems.Add(Error(partSpan, "A const needs a constant value, so adding the keyword can't meet 'require modifier const'; use 'forbid' for the declarations that must not be const"));
                    }

                    if (CheckCanCarry(declared, keyword, partSpan) is { } cannot)
                    {
                        problems.Add(cannot);
                    }

                    CheckVariables(verb.Text, part.Node, clauses, null, problems);
                    return problems.HasErrors() ? Fail<BoundEffect>(problems)
                        : Bound<BoundEffect>.Of(require ? new BoundRequireModifier(keyword, declared) : new BoundForbidModifier(keyword, declared)).With(problems);
                }

                case NosfyGrammar.AccessPartPartSyntax { Accesses: { } accesses }:
                {
                    if (!require)
                    {
                        return Fail<BoundEffect>(problems.Append(NotSupported(partSpan, "'forbid access'", "filter 'where access=' under 'on', or write 'require access' with the accessibility each declaration must have")));
                    }

                    var keywords = ConditionBinder.KeyValuesOf(accesses.Node, NosfyGrammar.Kind.Access).ToList();
                    if (keywords.Count != 1)
                    {
                        return Fail<BoundEffect>(problems.Append(Error(accesses.Node.Span, "A 'require access' gives the one accessibility each declaration must have")));
                    }

                    CheckVariables(verb.Text, part.Node, clauses, null, problems);
                    return problems.HasErrors() ? Fail<BoundEffect>(problems)
                        : Bound<BoundEffect>.Of(new BoundRequireModifier(keywords[0], declared)).With(problems);
                }

                case NosfyGrammar.AttributePartPartSyntax { SymbolTest: { } type }:
                {
                    var attribute = References.BindOneAttribute(type, "'attribute' on the verb's line", "use a 'case' for each");
                    problems.AddRange(attribute.Problems);
                    CheckVariables(verb.Text, part.Node, clauses, null, problems);
                    return !attribute.HasValue || problems.HasErrors() ? Fail<BoundEffect>(problems)
                        : Bound<BoundEffect>.Of(require ? new BoundRequireAttribute(attribute.Value, declared) : new BoundForbidAttribute(attribute.Value, declared)).With(problems);
                }

                case NosfyGrammar.FilePartPartSyntax { Literals: { } literals }:
                {
                    if (literals.Strings.Count > 1)
                    {
                        return Fail<BoundEffect>(problems.Append(Error(literals.Node.Span, require
                            ? "A 'require file' gives the one file name each type must be declared in"
                            : "A 'forbid file' takes one glob; for several, use a 'case' for each")));
                    }

                    var glob = NameBinder.BindFileGlob(literals.Strings[0]);
                    problems.AddRange(glob.Problems);
                    if (require && glob.TryGet(out var requiredGlob) && requiredGlob.IndexOfAny(new[] { '*', '?' }) >= 0)
                    {
                        problems.Add(Error(literals.Strings[0].Token.Span, "A 'require file' with a wildcard can't say which file name would satisfy it; give the whole name, as in 'file=\"{name}.cs\"'"));
                    }

                    if (CheckCanCarry(declared, null, partSpan) is { } cannot)
                    {
                        problems.Add(cannot);
                    }

                    CheckVariables(verb.Text, part.Node, clauses, null, problems);
                    return !glob.HasValue || problems.HasErrors() ? Fail<BoundEffect>(problems)
                        : Bound<BoundEffect>.Of(require ? new BoundRequireFile(glob.Value, declared) : new BoundForbidFile(glob.Value, declared)).With(problems);
                }

                case NosfyGrammar.BasePartPartSyntax { SymbolTest: { } forbiddenTest } when !require:
                {
                    // `forbid base X`: a base matching X at any depth; narrowing it goes in the value, as a selector.
                    var type = Conditions.BindSymbolTest(forbiddenTest, ValuePlace.Type("'base' on the verb's line"));
                    problems.AddRange(type.Problems);
                    if (CheckCanRelate(declared, verb, FirstToken(part.Node)) is { } cannot)
                    {
                        problems.Add(cannot);
                    }

                    CheckVariables(verb.Text, part.Node, clauses, null, problems);
                    return !type.HasValue || problems.HasErrors() ? Fail<BoundEffect>(problems)
                        : Bound<BoundEffect>.Of(new BoundForbidBase(type.Value, declared)).With(problems);
                }

                case NosfyGrammar.BasePartPartSyntax { SymbolTest: { } baseTest }:
                {
                    // `base=X|Y`: a base type matching X or Y. Narrowing it goes in the value, as a selector.
                    var type = Conditions.BindSymbolTest(baseTest, ValuePlace.Type("'base' on the verb's line"));
                    problems.AddRange(type.Problems);
                    if (CheckCanRelate(declared, verb, FirstToken(part.Node)) is { } cannot)
                    {
                        problems.Add(cannot);
                    }

                    var variables = CheckVariables(verb.Text, part.Node, clauses, part, problems);
                    if (!type.HasValue || problems.HasErrors())
                    {
                        return Fail<BoundEffect>(problems);
                    }

                    // {expected} reads "A or B" for alternatives, as a message says it.
                    var target = type.Value is BoundSymbolPredicate single
                        ? ReferenceBinder.Display(single.Reference)
                        : string.Join(" or ", baseTest.SymbolAlts.Select(alt => Written(alt.Node)));
                    return Bound<BoundEffect>.Of(new BoundRequireRelation(type.Value, target, declared, variables.Names, variables.Bindings)).With(problems);
                }

                case NosfyGrammar.TypePartPartSyntax { SymbolTest: { } typeTest }:
                    return BindDeclaredType(verb, require, part, typeTest, returns: false, declared, clauses, problems);

                case NosfyGrammar.ReturnPartPartSyntax { SymbolTest: { } returnTest }:
                    return BindDeclaredType(verb, require, part, returnTest, returns: true, declared, clauses, problems);

                default:
                    return Fail<BoundEffect>(problems);
            }
        }

        /// <summary>`type C` or `return C`: C is a type test, and the declarations `on` matches must be ones that hold or return a type.</summary>
        private Bound<BoundEffect> BindDeclaredType(Token verb, bool require, NosfyGrammar.PartSyntax part, NosfyGrammar.SymbolTestSyntax test, bool returns, BoundPredicate declared, Clauses clauses, List<Problem> problems)
        {
            var key = returns ? "return" : "type";
            var type = Conditions.BindSymbolTest(test, ValuePlace.Type($"'{key}' on the verb's line"));
            problems.AddRange(type.Problems);
            var kinds = DeclarationKindsOf.Of(declared, name => Selectors.ConditionOf(name));
            var tested = returns ? DeclarationKindsOf.Returning : DeclarationKindsOf.Holding;
            if ((kinds & tested) == 0)
            {
                problems.Add(Error(FirstToken(part.Node).Span, returns
                    ? $"This rule's declarations are {DeclarationKindsOf.Describe(kinds)}, and 'return' is what a method, local function or delegate returns, so it would never report; for the type a property, field, parameter, local or event holds, write '{verb.Text} type'"
                    : $"This rule's declarations are {DeclarationKindsOf.Describe(kinds)}, and 'type' is what a property, field, parameter, local or event holds, so it would never report; for what a method returns, write '{verb.Text} return'"));
            }

            CheckVariables(verb.Text, part.Node, clauses, null, problems);
            return !type.HasValue || problems.HasErrors() ? Fail<BoundEffect>(problems)
                : Bound<BoundEffect>.Of(new BoundDeclaredType(type.Value, returns, require, Written(test.Node), declared)).With(problems);
        }

        private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        /// <summary>
        /// The effect's type variables. A `require base X` binds them in the `base=N` filters of
        /// the `where` lines that test its owner, under an `on` or unindented, where N is one name,
        /// and X uses them; X may use only variables such a filter binds. A filter binds when it
        /// stands on its own on a `where` line or a line under it, not after `not` or beside `or`,
        /// and not in a `not where`. A variable anywhere else is NOSFY002, as is one inside another
        /// type argument.
        /// </summary>
        /// <param name="occurrence">The occurrence's node.</param>
        /// <param name="basePart">The `base=` part a `require` asks for; null for any other occurrence.</param>
        private (ImmutableArray<string> Names, ImmutableArray<BoundTypeBinding> Bindings) CheckVariables(
            string verb, NosfyGrammar.Node occurrence, Clauses clauses, NosfyGrammar.PartSyntax? basePart, List<Problem> problems)
        {
            var none = (ImmutableArray<string>.Empty, ImmutableArray<BoundTypeBinding>.Empty);
            var inOccurrence = TypeVariables.In(occurrence);
            var inClauses = TypeVariables.In(clauses.Nodes);
            if (inOccurrence.Count == 0 && inClauses.Count == 0)
            {
                return none;
            }

            if (basePart == null)
            {
                problems.AddRange(TypeVariables.NotHere(inOccurrence.Concat(inClauses), verb != "require"
                    ? $"A type variable in a '{verb}'"
                    : "A type variable in a 'require' whose occurrence isn't 'base'"));
                return none;
            }

            // The `where` lines that test the owner: under each `on`, and unindented.
            var owners = clauses.Places.Where(c => c.ClauseWord == NosfyGrammar.ClauseWord.On)
                .SelectMany(on => on.WhereBlock?.Wheres ?? (IReadOnlyList<NosfyGrammar.WhereSyntax>)System.Array.Empty<NosfyGrammar.WhereSyntax>())
                .Concat(clauses.Wheres)
                .Where(where => !where.Not)
                .ToList();
            var filters = new List<NosfyGrammar.BaseFilterFilterSyntax>();
            void Collect(NosfyGrammar.FiltersSyntax? line)
            {
                foreach (var chain in line?.FilterChains ?? (IReadOnlyList<NosfyGrammar.FilterChainSyntax>)System.Array.Empty<NosfyGrammar.FilterChainSyntax>())
                {
                    if (chain.Filters.Count == 1 && chain.Filters[0].Choice?.Value is NosfyGrammar.BaseFilterFilterSyntax filter)
                    {
                        filters.Add(filter);
                    }
                }
            }

            foreach (var where in owners)
            {
                Collect(where.Filters);
            }

            var names = new List<string>();
            var bindings = new List<BoundTypeBinding>();
            var binding = new List<NosfyGrammar.Node>();
            foreach (var filter in filters)
            {
                if (filter.SymbolTest is not { SymbolAlts: { Count: 1 } alts } || alts[0].Choice?.Value is not NosfyGrammar.NameTestSyntax { Parameters: null, Pattern: { HasWildcards: false } name })
                {
                    continue;
                }

                binding.Add(filter.Node);
                var here = TypeVariables.In(filter.Node);
                if (here.Count == 0)
                {
                    continue;
                }

                var nested = here.Select(TypeVariables.Nested).OfType<Problem>().ToList();
                problems.AddRange(nested);
                if (nested.Count == 0 && !here.Any(use => use.ReportedElsewhere)
                    && References.BindSymbol(name.PatternParts.Select(p => p.Choice?.Value).OfType<NosfyGrammar.NamePartSyntax>().ToList(), name.Node.Span).TryGetWithoutErrors(out var reference)
                    && reference is BoundSymbolPredicate symbol)
                {
                    bindings.Add(new BoundTypeBinding(symbol.Reference));
                    names.AddRange(here.Select(use => use.Name).Where(n => !names.Contains(n)));
                }
            }

            bool Binds(TypeVariables.Use use) => binding.Any(node => node.Span.Start <= use.Span.Start && use.Span.End <= node.Span.End);
            var mentioned = new HashSet<string>(inClauses.Where(Binds).Select(use => use.Name));
            problems.AddRange(TypeVariables.NotHere(inClauses.Where(use => !Binds(use)), "A type variable in a filter other than a 'base=' that tests the declaration"));
            foreach (var use in inOccurrence.Where(use => !use.ReportedElsewhere))
            {
                if (TypeVariables.Nested(use) is { } nested)
                {
                    problems.Add(nested);
                }
                else if (!mentioned.Contains(use.Name))
                {
                    problems.Add(Error(use.Span, $"Nothing binds '{use.Name}'; bind it in a 'base=' filter of the declaration, as in 'on class' with 'where base=IValidator<{use.Name}>' under it, or write '_' for any type"));
                }
            }

            return (names.ToImmutableArray(), bindings.ToImmutableArray());
        }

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
        /// A `require base` whose declarations, as far as their kinds tell, can't have a base
        /// class or interface, so it could never report.
        /// </summary>
        private Problem? CheckCanRelate(BoundPredicate declaration, Token verb, Token keyword)
        {
            var kinds = DeclarationKindsOf.Of(declaration, name => Selectors.ConditionOf(name));
            var related = DeclarationKinds.Class | DeclarationKinds.Struct | DeclarationKinds.Interface;
            return (kinds & related) == 0
                ? Error(keyword.Span, $"This rule's declarations are {DeclarationKindsOf.Describe(kinds)}, which can't have a base class or interface, so it would never report; '{verb.Text} base' goes on {DeclarationKindsOf.Describe(related)}")
                : null;
        }

        /// <summary>Syntax as written, its tokens spaced as in C#, as in "Contoso.IHandler<_, _> or Contoso.IHandler<_>".</summary>
        public static string Written(NosfyGrammar.Node node)
        {
            var text = new System.Text.StringBuilder();
            string? previous = null;
            foreach (var leaf in Leaves(node))
            {
                var token = leaf.Token.Kind switch
                {
                    TokenKind.String => "\"" + leaf.Token.Text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
                    TokenKind.InlineCode => "`" + leaf.Token.Text + "`",
                    _ => leaf.Token.Text,
                };
                if (token.Length == 0)
                {
                    continue;
                }

                if (previous != null && previous is not ("." or "<" or "(" or "[" or "=" or "|" or "$") && token is not ("." or "<" or ">" or "," or ")" or "]" or "=" or "|" or "("))
                {
                    text.Append(' ');
                }

                text.Append(token);
                previous = token;
            }

            return text.ToString();
        }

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
                    var place = through == null ? $"'custom={custom.Method}'" : $"'custom={custom.Method}' in selector {through.Name}";
                    return Warning(
                        NosfyDiagnostics.UnconstrainedCustom,
                        through?.Span ?? custom.Span,
                        $"{place} runs on every reference in the project. A custom method is narrowed by the names on the reference's line and by the filters ANDed with it; name a type or member there to reduce calls to it.");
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
            BoundDeclaredInPredicate declaredIn => UnnamedCustoms(declaredIn.Operand, through, seen),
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
