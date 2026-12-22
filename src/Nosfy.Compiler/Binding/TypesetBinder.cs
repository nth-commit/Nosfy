using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds a file's typesets. A typeset is a named type test. In the list form its value, after
    /// '=', is a type test, and it holds for a type the test holds for. In the scan form its value
    /// is a type variable alone, and it holds for each type the variable binds to in the
    /// declarations its `on` lines name. Each binds on its own, as a selector does (see
    /// <see cref="SelectorBinder"/>), which also finds them by name.
    /// </summary>
    internal sealed class TypesetBinder : SectionBinder
    {
        public TypesetBinder(BindSession session)
            : base(session)
        {
        }

        // Typeset ::= 'typeset' Identifier '=' SymbolTest TypesetBlock?
        /// <summary>
        /// A typeset's test. Of the list form: its value, a type test that holds no selector and
        /// no kind of member, with only examples under it. Of the scan form, as in
        /// 'typeset Entity = $T': its `on` lines, then its examples.
        /// </summary>
        public Bound<BoundPredicate> Bind(NosfyGrammar.TypesetSyntax typeset)
        {
            if (typeset.SymbolTest is not { } value || value.Node.ErrorAtEnd() != null || Failed(typeset.Node))
            {
                return Bound<BoundPredicate>.Failed;
            }

            var alternatives = value.SymbolAlts;
            if (alternatives.Any(alt => alt.Choice?.Value is NosfyGrammar.VariableSymbolSymbolAltSyntax))
            {
                return alternatives.Count == 1 && alternatives[0].Choice?.Value is NosfyGrammar.VariableSymbolSymbolAltSyntax { Identifier: { } variable }
                    ? BindScan(typeset, "$" + variable.Text)
                    : Fail<BoundPredicate>(Error(value.Node.Span, "A scan's value is '$T' alone; combine sets in another typeset, as 'typeset Stored = Entity|OwnedType'"));
            }

            var problems = CheckLines(typeset);
            if (ConditionBinder.CheckSpacing(value.Node) is { } spaced)
            {
                problems.Add(spaced);
            }

            if (problems.Count > 0)
            {
                return Fail<BoundPredicate>(problems);
            }

            // One report per typeset: a value that repeats '$T' over alternatives has one mistake.
            return Conditions.BindSymbolTest(value, ValuePlace.Typeset)
                .Unless(TypeVariables.NotHere(TypeVariables.In(value.Node), "A type variable in a typeset").Take(1).ToList());
        }

        /// <summary>Whether a typeset is of the scan form: its value is a type variable alone.</summary>
        public static bool IsScan(NosfyGrammar.TypesetSyntax typeset) =>
            typeset.SymbolTest?.SymbolAlts is { Count: 1 } alts && alts[0].Choice?.Value is NosfyGrammar.VariableSymbolSymbolAltSyntax;

        /// <summary>The lines under a typeset of the list form, which are its examples.</summary>
        private static List<Problem> CheckLines(NosfyGrammar.TypesetSyntax typeset)
        {
            var problems = new List<Problem>();
            foreach (var line in typeset.TypesetBlock?.Lines ?? System.Array.Empty<NosfyGrammar.TypesetBlockLine>())
            {
                if (line.Value is not NosfyGrammar.TypesetItemSyntax { Choice: NosfyGrammar.ClauseSyntax clause })
                {
                    continue;
                }

                var word = FirstToken(clause.Node);
                var on = clause.Choice?.Value is NosfyGrammar.PlaceClauseClauseSyntax { ClauseWord: NosfyGrammar.ClauseWord.On };
                problems.Add(Error(word.Span, on
                    ? "'on' lines belong to a scan, whose value is '$T' alone"
                    : "A typeset's types are on its line, after '=', and only its examples go under it"));
            }

            return problems;
        }

        /// <summary>
        /// A scan: each `on` line, with the `where` lines under it, names declarations, and the
        /// set holds the types <paramref name="variable"/> binds to in those the lines hold for.
        /// `on` lines are alternatives. The variable binds in a `type=`, `return=` or `base=` filter
        /// that stands on its own on a `where` line, where it is a whole type argument.
        /// </summary>
        /// <param name="variable">With its '$', as in "$T".</param>
        private Bound<BoundPredicate> BindScan(NosfyGrammar.TypesetSyntax typeset, string variable)
        {
            var problems = new List<Problem>();
            var ons = new List<NosfyGrammar.PlaceClauseClauseSyntax>();
            var broken = false;
            var exampleSeen = false;
            foreach (var line in typeset.TypesetBlock?.Lines ?? System.Array.Empty<NosfyGrammar.TypesetBlockLine>())
            {
                switch (line.Value)
                {
                    case NosfyGrammar.TypesetItemSyntax { Choice: NosfyGrammar.ExampleSyntax }:
                        exampleSeen = true;
                        break;
                    case NosfyGrammar.TypesetItemSyntax { Choice: NosfyGrammar.ClauseSyntax clause } when Failed(clause.Node) || clause.Node.ErrorAtEnd() != null:
                        broken = true;
                        break;
                    case NosfyGrammar.TypesetItemSyntax { Choice: NosfyGrammar.ClauseSyntax { Choice.Value: NosfyGrammar.PlaceClauseClauseSyntax { ClauseWord: NosfyGrammar.ClauseWord.On } on } }:
                        if (on.Not)
                        {
                            problems.Add(Error(EffectBinder.Head(on.Node), $"'on' lines are alternatives, so 'not' can't go before one; write 'not where is={(on.Subjects is { } subjects ? EffectBinder.Written(subjects.Node).Replace(" or ", "|") : "D")}' under the 'on' line"));
                        }
                        else if (exampleSeen)
                        {
                            problems.Add(Error(EffectBinder.Head(on.Node), "A scan's 'on' lines come before its examples"));
                        }
                        else
                        {
                            ons.Add(on);
                        }

                        break;
                    case NosfyGrammar.TypesetItemSyntax { Choice: NosfyGrammar.ClauseSyntax { Choice.Value: NosfyGrammar.PlaceClauseClauseSyntax { ClauseWord: NosfyGrammar.ClauseWord.Of } of } }:
                        problems.Add(Error(EffectBinder.Head(of.Node), "A scan names the declarations it reads with 'on' lines; 'of' names the declaration a counterpart belongs to, under 'require counterpart' or 'forbid counterpart'"));
                        break;
                    case NosfyGrammar.TypesetItemSyntax { Choice: NosfyGrammar.ClauseSyntax { Choice.Value: NosfyGrammar.PlaceClauseClauseSyntax place } }:
                        problems.Add(Error(EffectBinder.Head(place.Node), "A scan names the declarations it reads with 'on' lines; 'inside' and 'via' test where an occurrence is written, and a scan has no occurrence"));
                        break;
                    case NosfyGrammar.TypesetItemSyntax { Choice: NosfyGrammar.ClauseSyntax { Choice.Value: NosfyGrammar.WhereSyntax where } }:
                        problems.Add(Error(EffectBinder.Head(where.Node), "In a scan, a 'where' filters the 'on' line it is indented under; indent it under one"));
                        break;
                }
            }

            if (broken)
            {
                return Fail<BoundPredicate>(problems);
            }

            if (ons.Count == 0 && problems.Count == 0)
            {
                var name = typeset.Identifier?.Text ?? "Entity";
                problems.Add(Error(typeset.SymbolTest!.Node.Span, $"'typeset {name} = {variable}' scans the declarations its 'on' lines name; add one, as 'on property'"));
            }

            var lines = new List<BoundScanLine>();
            foreach (var on in ons)
            {
                var line = BindScanLine(on, variable);
                problems.AddRange(line.Problems);
                if (line.TryGet(out var bound))
                {
                    lines.Add(bound);
                }
            }

            if (problems.HasErrors() || lines.Count != ons.Count)
            {
                return Fail<BoundPredicate>(problems);
            }

            var seen = new HashSet<string>();
            var shareable = lines.All(line => Shareable(line.Declaration, seen));
            return Bound<BoundPredicate>.Of(new BoundScanPredicate(variable, lines.ToImmutableArray(), shareable)).With(problems);
        }

        /// <summary>Kinds a scan doesn't read: their declarations are in method bodies, which a referenced assembly doesn't carry.</summary>
        private static readonly HashSet<string> UnscannedKinds = new HashSet<string> { "local", "local_function", "type_parameter" };

        /// <summary>One `on` line of a scan: its declarations, the filters that bind, and what an assembly must reach to declare a match.</summary>
        private Bound<BoundScanLine> BindScanLine(NosfyGrammar.PlaceClauseClauseSyntax on, string variable)
        {
            if (on.Subjects is not { } subjects)
            {
                return Bound<BoundScanLine>.Failed;
            }

            var problems = new List<Problem>();
            foreach (var alt in subjects.SymbolTests.SelectMany(test => test.SymbolAlts))
            {
                if (alt.Choice?.Value is NosfyGrammar.SymbolKind && UnscannedKinds.Contains(alt.Node.Words()))
                {
                    problems.Add(NotSupported(alt.Node.Span, $"A scan of '{alt.Node.Words()}' declarations", "a scan reads types, their members and the parameters of methods, constructors and indexers"));
                }
            }

            var declaration = Effects.BindClause(on, subjects, CustomPlace.ScanOn);
            problems.AddRange(declaration.Problems);

            // The filters that stand on their own on a `where` line under the `on`, not after `not` or beside `or`.
            var single = (on.WhereBlock?.Wheres ?? (IReadOnlyList<NosfyGrammar.WhereSyntax>)System.Array.Empty<NosfyGrammar.WhereSyntax>())
                .Where(where => !where.Not)
                .SelectMany(where => where.Filters?.FilterChains ?? (IReadOnlyList<NosfyGrammar.FilterChainSyntax>)System.Array.Empty<NosfyGrammar.FilterChainSyntax>())
                .Where(chain => chain.Filters.Count == 1)
                .Select(chain => chain.Filters[0])
                .ToList();

            var bindings = new List<BoundTypeBinding>();
            var binding = new List<NosfyGrammar.Node>();
            foreach (var filter in single)
            {
                (BoundRelation? relation, NosfyGrammar.SymbolTestSyntax? test) = filter.Choice?.Value switch
                {
                    NosfyGrammar.TypeFilterFilterSyntax type => (BoundRelation.ValueType, type.SymbolTest),
                    NosfyGrammar.ReturnFilterFilterSyntax returns => (BoundRelation.Returns, returns.SymbolTest),
                    NosfyGrammar.BaseFilterFilterSyntax @base => (BoundRelation.Base, @base.SymbolTest),
                    _ => ((BoundRelation?)null, (NosfyGrammar.SymbolTestSyntax?)null),
                };
                if (relation is not { } bound
                    || test is not { SymbolAlts: { Count: 1 } alts }
                    || alts[0].Choice?.Value is not NosfyGrammar.NameTestSyntax { Parameters: null, Pattern: { HasWildcards: false } name })
                {
                    continue;
                }

                var here = TypeVariables.In(filter.Node);
                if (here.Count == 0)
                {
                    continue;
                }

                binding.Add(filter.Node);
                var nested = here.Select(TypeVariables.Nested).OfType<Problem>().ToList();
                problems.AddRange(nested);
                if (nested.Count == 0 && !here.Any(use => use.ReportedElsewhere)
                    && References.BindSymbol(name.PatternParts.Select(p => p.Choice?.Value).OfType<NosfyGrammar.NamePartSyntax>().ToList(), name.Node.Span).TryGetWithoutErrors(out var reference)
                    && reference is BoundSymbolPredicate symbol)
                {
                    bindings.Add(new BoundTypeBinding(symbol.Reference, bound));
                }
            }

            var uses = TypeVariables.In(on.Node);
            bool Binds(TypeVariables.Use use) => binding.Any(node => node.Span.Start <= use.Span.Start && use.Span.End <= node.Span.End);
            problems.AddRange(TypeVariables.NotHere(uses.Where(use => !Binds(use)), "A type variable in a scan's filter other than a 'type=', 'return=' or 'base=' that stands on its own"));
            if (!uses.Any(use => use.Name == variable && Binds(use)) && !problems.HasErrors())
            {
                problems.Add(Error(EffectBinder.Head(on.Node), $"Nothing binds '{variable}'; bind it in 'type=', 'return=' or 'base=', as 'where type=Contoso.DbSet<{variable}>'"));
            }

            if (!declaration.HasValue || problems.HasErrors())
            {
                return Fail<BoundScanLine>(problems);
            }

            var requires = single.Select(Requirement).OfType<ImmutableArray<string>>().ToImmutableArray();
            return Bound<BoundScanLine>.Of(new BoundScanLine(declaration.Value, bindings.ToImmutableArray(), requires)).With(problems);
        }

        /// <summary>
        /// The types one of which a declaration's assembly must reach for a filter to hold: the
        /// names in a `type=`, `return=` or `base=` value, and those under `any()` or `base()` in
        /// an `is=` or `declared_in=` value, when each alternative is one of those. Null when the
        /// filter tells nothing of the assembly.
        /// </summary>
        private ImmutableArray<string>? Requirement(NosfyGrammar.FilterSyntax filter)
        {
            (NosfyGrammar.SymbolTestSyntax? test, bool related) = filter.Choice?.Value switch
            {
                NosfyGrammar.TypeFilterFilterSyntax type => (type.SymbolTest, true),
                NosfyGrammar.ReturnFilterFilterSyntax returns => (returns.SymbolTest, true),
                NosfyGrammar.BaseFilterFilterSyntax @base => (@base.SymbolTest, true),
                NosfyGrammar.IsFilterFilterSyntax @is => (@is.SymbolTest, false),
                NosfyGrammar.DeclaredInFilterFilterSyntax declaredIn => (declaredIn.SymbolTest, false),
                _ => ((NosfyGrammar.SymbolTestSyntax?)null, false),
            };

            return test != null && Names(test, related) is { Count: > 0 } names ? names.ToImmutableArray() : null;
        }

        /// <param name="plain">Whether a name on its own counts, as in a `type=` value; under `any()` and `base()` it always does.</param>
        private List<string>? Names(NosfyGrammar.SymbolTestSyntax test, bool plain)
        {
            var names = new List<string>();
            foreach (var alt in test.SymbolAlts)
            {
                switch (alt.Choice?.Value)
                {
                    case NosfyGrammar.AnySymbolSymbolAltSyntax { SymbolTest: { } operand } when Names(operand, plain: true) is { } inner:
                        names.AddRange(inner);
                        break;
                    case NosfyGrammar.BaseSymbolSymbolAltSyntax { SymbolTest: { } operand } when Names(operand, plain: true) is { } inner:
                        names.AddRange(inner);
                        break;
                    case NosfyGrammar.NameTestSyntax { Parameters: null, Pattern: { HasWildcards: false } pattern } when plain && Reference(pattern) is { } reference:
                        names.Add(reference);
                        break;
                    default:
                        return null;
                }
            }

            return names;
        }

        /// <summary>A type's name without its type arguments; null for a selector's, a typeset's or a C# keyword.</summary>
        private string? Reference(NosfyGrammar.PatternSyntax pattern)
        {
            var parts = pattern.PatternParts.Select(p => p.Choice?.Value).OfType<NosfyGrammar.NamePartSyntax>().ToList();
            if (parts.Count == 1 && parts[0].Identifier is { Text: var single }
                && (Session.Facts.Selectors.ByName.ContainsKey(single) || Session.Facts.Selectors.Typesets.ContainsKey(single) || ReferenceBinder.CSharpTypeNames.ContainsKey(single)))
            {
                return null;
            }

            return References.BindSymbol(parts, pattern.Node.Span).TryGetWithoutErrors(out var bound) && bound is BoundSymbolPredicate symbol
                ? BoundNames.Definition(symbol.Reference)
                : null;
        }

        /// <summary>
        /// Whether what a scan's line finds in a referenced assembly depends on the assembly
        /// alone: no `custom` method and no other scan among its tests, through the selectors and
        /// typesets it uses.
        /// </summary>
        private bool Shareable(BoundPredicate predicate, HashSet<string> seen) => predicate switch
        {
            BoundCustomPredicate or BoundScanPredicate => false,
            BoundSymbolPredicate symbol => !symbol.Reference.Contains("@"),
            BoundParametersPredicate parameters => parameters.Pattern.All(type => type == null || !type.Reference.Contains("@")),
            BoundSelectorPredicate selector => !seen.Add(selector.Name) || Selectors.ConditionOf(selector.Name) is not { } condition || Shareable(condition, seen),
            BoundOrPredicate or => or.Operands.All(o => Shareable(o, seen)),
            BoundAndPredicate and => and.Operands.All(o => Shareable(o, seen)),
            BoundNotPredicate not => Shareable(not.Operand, seen),
            BoundRelationPredicate relation => Shareable(relation.Operand, seen),
            BoundInPredicate @in => Shareable(@in.Operand, seen),
            BoundDeclaredInPredicate declaredIn => Shareable(declaredIn.Operand, seen),
            BoundAttributePredicate attribute => Shareable(attribute.Type, seen),
            BoundViaPredicate via => Shareable(via.Method, seen),
            _ => true,
        };
    }
}
