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
    /// Binds filters and symbol tests: the lines of a `where` and of a selector, each `key=value`
    /// filter, and the values that test a symbol or a type, with `|`, `any()`, `base()`, `not()`
    /// and `declared_in()`.
    /// </summary>
    internal sealed class ConditionBinder : SectionBinder
    {
        public ConditionBinder(BindSession session)
            : base(session)
        {
        }

        /// <summary>
        /// A `where` line, whose filters all hold. `not where` negates the line as a whole.
        /// </summary>
        public Bound<BoundPredicate> BindWhere(NosfyGrammar.WhereSyntax where, CustomPlace place)
        {
            if (where.Filters is not { } filters || Broken(where.Node))
            {
                return Bound<BoundPredicate>.Failed;
            }

            var line = BindFilterLines(new FilterLine?[] { new FilterLine(filters) }, place);
            return where.Not ? line.Select(Not) : line;
        }

        /// <summary>
        /// An error for each `return=` or `type=` whose subject, as far as the filters beside it
        /// tell, is never of a kind the key tests: `return=` on properties asks for `type=`, and
        /// `type=` on methods for `return=`. A subject that may be of either kind, as `member`,
        /// keeps the filter, which then holds only for the kinds it tests.
        /// </summary>
        public IReadOnlyList<Problem> TypeKeyProblems(BoundPredicate predicate)
        {
            var problems = new List<Problem>();
            Walk(predicate, DeclarationKinds.All);
            return problems;

            void Walk(BoundPredicate test, DeclarationKinds context)
            {
                switch (test)
                {
                    case BoundAndPredicate and:
                        for (var i = 0; i < and.Operands.Length; i++)
                        {
                            var others = and.Operands.Where((_, j) => j != i).ToImmutableArray();
                            var kinds = context & (others.IsEmpty ? DeclarationKinds.All : DeclarationKindsOf.Of(new BoundAndPredicate(others), name => Selectors.ConditionOf(name)));
                            Walk(and.Operands[i], kinds);
                        }

                        break;
                    case BoundOrPredicate or:
                        foreach (var operand in or.Operands)
                        {
                            Walk(operand, context);
                        }

                        break;
                    case BoundRelationPredicate { Relation: BoundRelation.Returns or BoundRelation.ValueType } relation:
                        Check(relation, context);
                        Walk(relation.Operand, DeclarationKinds.All);
                        break;
                    case BoundRelationPredicate relation:
                        Walk(relation.Operand, DeclarationKinds.All);
                        break;
                    case BoundNotPredicate not:
                        Walk(not.Operand, DeclarationKinds.All);
                        break;
                    case BoundInPredicate inside:
                        Walk(inside.Operand, DeclarationKinds.All);
                        break;
                    case BoundDeclaredInPredicate declaredIn:
                        Walk(declaredIn.Operand, DeclarationKinds.All);
                        break;
                }
            }

            void Check(BoundRelationPredicate relation, DeclarationKinds kinds)
            {
                var returns = relation.Relation == BoundRelation.Returns;
                var tested = returns ? DeclarationKindsOf.Returning : DeclarationKindsOf.Holding;
                if (relation.Span.IsEmpty || kinds == DeclarationKinds.All || kinds == DeclarationKinds.None || (kinds & tested) != 0)
                {
                    return;
                }

                var value = relation.Value;
                problems.Add(Error(relation.Span, returns
                    ? $"'return=' tests what a method, local function or delegate returns, and these declarations are {DeclarationKindsOf.Describe(kinds)}; for the type a property, field, parameter, local or event holds, write 'type={value}'"
                    : $"'type=' tests the type a property, field, parameter, local or event holds, and these declarations are {DeclarationKindsOf.Describe(kinds)}; for what a method returns, write 'return={value}'"));
            }
        }

        /// <summary>
        /// The `where` lines that test one subject. Its `where` lines bind as one set of lines,
        /// so the facets of a name on them join into one test of the name, as a selector's lines
        /// do. Each `not where` negates its own line.
        /// </summary>
        public Bound<ImmutableArray<BoundPredicate>> BindWheres(IEnumerable<(NosfyGrammar.WhereSyntax Where, CustomPlace Place)> wheres)
        {
            var lines = wheres.ToList();
            var binds = new List<Func<Bound<BoundPredicate>>>();
            var plain = lines.Where(w => !w.Where.Not).ToList();
            if (plain.Count > 0)
            {
                binds.Add(() => BindFilterLines(
                    plain.Select(w => w.Where.Filters is { } filters && !Broken(w.Where.Node) ? new FilterLine(filters, w.Place) : (FilterLine?)null).ToList(),
                    plain[0].Place));
            }

            binds.AddRange(lines.Where(w => w.Where.Not).Select(w => (Func<Bound<BoundPredicate>>)(() => BindWhere(w.Where, w.Place))));
            return Bound.All(binds, bind => bind()).Select(bound => bound.ToImmutableArray());
        }

        /// <inheritdoc cref="BindWheres(IEnumerable{ValueTuple{NosfyGrammar.WhereSyntax, CustomPlace}})"/>
        public Bound<ImmutableArray<BoundPredicate>> BindWheres(IEnumerable<NosfyGrammar.WhereSyntax> wheres, CustomPlace place) =>
            BindWheres(wheres.Select(w => (w, place)));

        /// <summary>
        /// Lines of filters that all hold, as in a selector. A line the parser couldn't read, or read out of place, has its error already, and
        /// fails the lines. The facets of a name among them join into one test of the name, since
        /// the prefix and suffix come off before the capitalization is checked.
        /// </summary>
        public Bound<BoundPredicate> BindFilterLines(IReadOnlyList<FilterLine?> lines, CustomPlace place)
        {
            var conjuncts = new List<Func<Bound<BoundPredicate>>>();
            var facets = new List<NameBinder.Facet>();
            var problems = new List<Problem>();
            Gather(lines, place, conjuncts, facets, problems);
            if (problems.Count > 0)
            {
                return Fail<BoundPredicate>(problems);
            }

            return Bound.All(conjuncts, bind => bind()).Select(bound => All(bound.ToImmutableArray()));

            void Gather(IReadOnlyList<FilterLine?> under, CustomPlace at, List<Func<Bound<BoundPredicate>>> into, List<NameBinder.Facet> named, List<Problem> found)
            {
                foreach (var line in under)
                {
                    if (line is not { } read || Broken(read.Filters.Node))
                    {
                        into.Add(() => Bound<BoundPredicate>.Failed);
                        continue;
                    }

                    var chains = read.Filters.FilterChains;
                    if (chains.Count > 1 && chains.FirstOrDefault(c => c.Filters.Count > 1) is { } or)
                    {
                        found.Add(Error(read.Filters.Node.Span, "Each side of 'or' is one filter, and this line has others beside it, so it would read two ways; for alternatives of several filters each, declare a selector for each alternative and join them with '|', as in 'where is=A|B'"));
                        continue;
                    }

                    if (SpaceAfterAny(chains) is { } any)
                    {
                        found.Add(any);
                        continue;
                    }

                    foreach (var chain in chains)
                    {
                        if (chain.Filters.Count == 1 && chain.Filters[0].Choice?.Value is NosfyGrammar.FacetSyntax facet)
                        {
                            if (named.Count == 0)
                            {
                                // The name test binds where its first facet stands.
                                into.Add(() => NameBinder.BindNameShape(facets).Select(shape => (BoundPredicate)new BoundNamePredicate(shape)));
                            }

                            if (CheckSpacing(facet.Node) is { } spaced)
                            {
                                found.Add(spaced);
                            }

                            named.Add(NameBinder.Of(facet));
                            continue;
                        }

                        var chainPlace = read.Place ?? at;
                        into.Add(() => BindChain(chain, chainPlace));
                    }
                }
            }
        }

        /// <summary>
        /// A value that ends in `any` with a name after a space, as in `return=any System.Exception`,
        /// which reads as `return=any` and a selector's name: an error that asks for `any(…)`.
        /// </summary>
        private Problem? SpaceAfterAny(IReadOnlyList<NosfyGrammar.FilterChainSyntax> chains)
        {
            for (var i = 1; i < chains.Count; i++)
            {
                if (chains[i - 1].Filters is { Count: 1 } before && ValueOf(before[0]) is { SymbolAlts: { Count: > 0 } alts }
                    && alts[alts.Count - 1].Choice?.Value is NosfyGrammar.AnySymbolSymbolAltSyntax { SymbolTest: null } any
                    && chains[i].Filters is { Count: 1 } after && after[0].Choice?.Value is NosfyGrammar.NameTestSyntax name)
                {
                    return Error(TextSpan.FromBounds(any.Node.Span.Start, name.Node.Span.End), $"A value has no spaces; for a type or its subtypes, write 'any({EffectBinder.Written(name.Node)})'");
                }
            }

            return null;
        }

        /// <summary>The value of a filter whose value is a symbol test; null for any other filter.</summary>
        private static NosfyGrammar.SymbolTestSyntax? ValueOf(NosfyGrammar.FilterSyntax filter) => filter.Choice?.Value switch
        {
            NosfyGrammar.IsFilterFilterSyntax f => f.SymbolTest,
            NosfyGrammar.AttributeFilterFilterSyntax f => f.SymbolTest,
            NosfyGrammar.ReturnFilterFilterSyntax f => f.SymbolTest,
            NosfyGrammar.TypeFilterFilterSyntax f => f.SymbolTest,
            NosfyGrammar.BaseFilterFilterSyntax f => f.SymbolTest,
            NosfyGrammar.DeclaredInFilterFilterSyntax f => f.SymbolTest,
            NosfyGrammar.NotFilterFilterSyntax { Filter: { } negated } => ValueOf(negated),
            _ => null,
        };

        /// <summary>Filters joined by `or`: one holds. Each side is one filter.</summary>
        private Bound<BoundPredicate> BindChain(NosfyGrammar.FilterChainSyntax chain, CustomPlace place) =>
            chain.Filters.Count == 1
                ? BindFilter(chain.Filters[0], place, inOr: false)
                : Bound.All(chain.Filters, filter => BindFilter(filter, place, inOr: true)).Select(bound => AnyOf(bound));

        /// <summary>A filter: `key=value`, or `not` before one.</summary>
        /// <param name="inOr">Whether the filter is a side of `or`.</param>
        private Bound<BoundPredicate> BindFilter(NosfyGrammar.FilterSyntax filter, CustomPlace place, bool inOr)
        {
            if (filter.Choice?.Value is NosfyGrammar.NotFilterFilterSyntax { Filter: { } negated })
            {
                return BindFilter(negated, place, inOr).Select(Not);
            }

            if (CheckSpacing(filter.Node) is { } spaced)
            {
                return Fail<BoundPredicate>(spaced);
            }

            // Under a scan's 'on', a type variable's error says what binds it.
            var scan = place == CustomPlace.ScanOn;
            return filter.Choice?.Value switch
            {
                NosfyGrammar.IsFilterFilterSyntax { SymbolTest: { } test } => BindSymbolTest(test, ValuePlace.Symbol("is=") with { InScan = scan }),
                NosfyGrammar.AttributeFilterFilterSyntax { SymbolTest: { } test } => CheckNegated(test, "attribute=", "not attribute=")
                    ?? BindSymbolTest(test, ValuePlace.Attribute("attribute=") with { InScan = scan })
                    .Select(type => (BoundPredicate)new BoundAttributePredicate(type)),
                NosfyGrammar.ReturnFilterFilterSyntax { SymbolTest: { } test } => BindSymbolTest(test, ValuePlace.Type("return=") with { InScan = scan })
                    .Select(type => (BoundPredicate)new BoundRelationPredicate(BoundRelation.Returns, type, filter.Node.Span, EffectBinder.Written(test.Node))),
                NosfyGrammar.TypeFilterFilterSyntax { SymbolTest: { } test } => BindSymbolTest(test, ValuePlace.Type("type=") with { InScan = scan })
                    .Select(type => (BoundPredicate)new BoundRelationPredicate(BoundRelation.ValueType, type, filter.Node.Span, EffectBinder.Written(test.Node))),
                NosfyGrammar.BaseFilterFilterSyntax { SymbolTest: { } test } => CheckNegated(test, "base=", "not base=")
                    ?? BindSymbolTest(test, ValuePlace.Type("base=") with { InScan = scan }).Select(type => (BoundPredicate)new BoundRelationPredicate(BoundRelation.Base, type)),
                NosfyGrammar.DeclaredInFilterFilterSyntax { SymbolTest: { } test } => CheckNegated(test, "declared_in=", "not declared_in=")
                    ?? BindSymbolTest(test, ValuePlace.Symbol("declared_in=") with { InScan = scan }).Select(container => (BoundPredicate)new BoundDeclaredInPredicate(container)),
                NosfyGrammar.ParametersFilterFilterSyntax { Parameters: { } parameters } => BindParameters(parameters),
                NosfyGrammar.CustomFilterFilterSyntax { Identifier: { } method } => BindCustom(method, place, inOr),
                NosfyGrammar.ModifierFilterFilterSyntax { Modifiers: { } modifiers } => Of(AnyOf(KeyValuesOf(modifiers.Node, NosfyGrammar.Kind.ModifierKeyword).Select(m => (BoundPredicate)new BoundModifierPredicate(m)))),
                NosfyGrammar.AccessFilterFilterSyntax { Accesses: { } accesses } => Of(AnyOf(KeyValuesOf(accesses.Node, NosfyGrammar.Kind.Access).Select(a => (BoundPredicate)new BoundKeywordPredicate(a)))),
                NosfyGrammar.FileFilterFilterSyntax { Literals: { } literals } => BindFiles(literals),
                NosfyGrammar.FacetSyntax facet => NameBinder.BindNameShape(new[] { NameBinder.Of(facet) }).Select(shape => (BoundPredicate)new BoundNamePredicate(shape)),
                NosfyGrammar.NameTestSyntax name => BindSelectorFilter(name),
                _ => Bound<BoundPredicate>.Failed,
            };
        }

        /// <summary>
        /// A name alone as a filter, as in `where Infrastructure`: a declared selector. Any other
        /// name, a typeset's included, is an error that asks for `is=`.
        /// </summary>
        private Bound<BoundPredicate> BindSelectorFilter(NosfyGrammar.NameTestSyntax name)
        {
            var written = EffectBinder.Written(name.Node);
            if (name.Parameters == null && name.Pattern is { PatternParts: { Count: 1 } parts } pattern
                && parts[0].Choice is NosfyGrammar.NamePartSyntax { Identifier: { } single, GenericSuffix: null } part && single.Text != "_")
            {
                if (Session.Facts.Selectors.ByName.ContainsKey(single.Text) && !Session.Facts.Aliases.Targets.ContainsKey(single.Text))
                {
                    return BindSingleName(single, part, ValuePlace.Symbol("is="));
                }

                // A typeset is a value, so a bare name after 'where' stays a selector's. This one
                // check decides it: to read 'where Entity' as 'where is=Entity', bind the name here
                // as the selector above does.
                if (Session.Facts.Selectors.IsTypeset(single.Text, Session.Facts.Aliases))
                {
                    return Fail<BoundPredicate>(Error(single.Span, $"'{single.Text}' is a typeset, a set of types; write 'where is={single.Text}'"));
                }

                if (Session.Facts.Aliases.Targets.ContainsKey(single.Text) || ReferenceBinder.CSharpTypeNames.ContainsKey(single.Text))
                {
                    return Fail<BoundPredicate>(Error(single.Span, $"A name alone as a filter is a selector's, and '{single.Text}' names a type or namespace; write 'is={single.Text}'"));
                }

                return Fail<BoundPredicate>(Error(single.Span, $"No selector is named '{single.Text}', and a name alone as a filter is a selector's; declare one, as in 'selector {single.Text} = is=class', or write 'is=' and a symbol's full name, as in 'is=Contoso.Orders.{single.Text}'"));
            }

            return Fail<BoundPredicate>(Error(name.Node.Span, $"A name alone as a filter is a selector's, and '{written}' names a symbol; write 'is={written}'"));
        }

        /// <summary>
        /// A value that tests a symbol or a type: alternatives joined by `|`, one of which holds.
        /// </summary>
        public Bound<BoundPredicate> BindSymbolTest(NosfyGrammar.SymbolTestSyntax test, ValuePlace place) =>
            Bound.All(test.SymbolAlts, alt => BindAlternative(alt, place)).Select(bound => AnyOf(bound));

        private Bound<BoundPredicate> BindAlternative(NosfyGrammar.SymbolAltSyntax alt, ValuePlace place)
        {
            var span = alt.Node.Span;
            switch (alt.Choice?.Value)
            {
                case NosfyGrammar.AnySymbolSymbolAltSyntax { SymbolTest: null }:
                    return Of(new BoundKeywordPredicate("any"));
                case NosfyGrammar.AnySymbolSymbolAltSyntax { SymbolTest: { } operand }:
                    if (CheckNestedAny(operand) is { } nested)
                    {
                        return Fail<BoundPredicate>(nested);
                    }

                    return CheckNegated(operand, "any(", "not(any(") ?? BindSymbolTest(operand, place)
                        .Select(bound => (BoundPredicate)new BoundOrPredicate(ImmutableArray.Create(bound, (BoundPredicate)new BoundRelationPredicate(BoundRelation.Base, bound))));
                case NosfyGrammar.BaseSymbolSymbolAltSyntax { SymbolTest: { } operand }:
                    return CheckNegated(operand, "base(", "not(base(") ?? BindSymbolTest(operand, place)
                        .Select(bound => (BoundPredicate)new BoundRelationPredicate(BoundRelation.Base, bound));
                case NosfyGrammar.NotSymbolSymbolAltSyntax { SymbolTest: { } operand }:
                    return BindSymbolTest(operand, place).Select(Not);
                case NosfyGrammar.DeclaredInSymbolSymbolAltSyntax { SymbolTest: { } operand }:
                    return CheckNegated(operand, "declared_in(", "not(declared_in(") ?? BindSymbolTest(operand, ValuePlace.Symbol("declared_in()") with { InTypeset = place.InTypeset, InScan = place.InScan })
                        .Select(bound => (BoundPredicate)new BoundDeclaredInPredicate(bound));
                case NosfyGrammar.VariableSymbolSymbolAltSyntax variable:
                    var written = EffectBinder.Written(variable.Node);
                    return Fail<BoundPredicate>(Error(span, place.InScan
                        ? $"A scan binds '{written}' as a whole type argument in a 'type=', 'return=' or 'base=' that stands on its own on a 'where' line, as in 'where type=Contoso.DbSet<{written}>' or 'where base=Contoso.IJob<{written}>'"
                        : $"A type variable such as '{written}' stands for a type argument, as in 'IHandler<{written}>'"));
                case NosfyGrammar.ExpressionSymbolSymbolAltSyntax:
                    return Fail<BoundPredicate>(Error(span, "'expression' is a place an occurrence can be written in, so it goes after a clause word: 'inside expression' or 'not inside expression'"));
                case NosfyGrammar.SymbolKind:
                    var kind = alt.Node.Words();
                    if (place.InTypeset && NotTypeKind(kind) is { } notType)
                    {
                        return Fail<BoundPredicate>(Error(span, $"A typeset holds types, and '{kind}' is {notType}{(notType == MemberKind ? "; for members, declare a selector" : "")}"));
                    }

                    return (place.TestsType || place.TestsAttribute) && NotTypeKind(kind) is { } what
                        ? Fail<BoundPredicate>(Error(span, $"'{place.Key}' tests a type, and '{kind}' is {what}"))
                        : Of(new BoundKeywordPredicate(kind));
                case NosfyGrammar.NameTestSyntax { Pattern: { } pattern } name:
                    if ((place.TestsType || place.TestsAttribute || place.InTypeset) && name.Parameters is { } list)
                    {
                        return Fail<BoundPredicate>(Error(list.Node.Span, place.InTypeset
                            ? "A parameter list goes after a member's name, and a typeset holds types"
                            : $"A parameter list goes after a member's name, and '{place.Key}' tests a type"));
                    }

                    return place.TestsAttribute ? BindAttributeName(pattern, place) : BindNameRef(pattern, name.Parameters, place);
                default:
                    return Bound<BoundPredicate>.Failed;
            }
        }

        private const string MemberKind = "a kind of member";

        /// <summary>What a kind that isn't a kind of type is, as in "a kind of member"; null for a kind of type.</summary>
        internal static string? NotTypeKind(string kind) => kind switch
        {
            "member" or "method" or "constructor" or "property" or "field" or "event" => MemberKind,
            "namespace" or "parameter" or "local" or "local_function" => "not a kind of type",
            _ => null,
        };

        /// <summary>
        /// An error for `not()` among the alternatives inside a function or after a key that
        /// would then hold almost always; null when there is none.
        /// </summary>
        /// <param name="written">The function or key as written before its value, as in "base(" or "base=".</param>
        /// <param name="instead">The form to write, as in "not(base(" or "not base=".</param>
        private static Bound<BoundPredicate>? CheckNegated(NosfyGrammar.SymbolTestSyntax test, string written, string instead)
        {
            var negated = test.SymbolAlts.FirstOrDefault(alt => alt.Choice?.Value is NosfyGrammar.NotSymbolSymbolAltSyntax);
            if (negated?.Choice?.Value is not NosfyGrammar.NotSymbolSymbolAltSyntax { SymbolTest: { } operand })
            {
                return null;
            }

            var inner = EffectBinder.Written(operand.Node);
            var close = written.EndsWith("(", StringComparison.Ordinal) ? ")" : "";
            var fix = instead + inner + new string(')', instead.Count(c => c == '('));
            if (written == "attribute=")
            {
                return Fail<BoundPredicate>(Error(negated.Node.Span, $"'attribute=not({inner})' holds for a symbol that carries any attribute other than '{inner}'; for a symbol without it, write '{fix}'"));
            }

            var why = written.TrimEnd('(', '=') switch
            {
                "base" => "since 'object' is a base that isn't it",
                "any" => "since every type is or derives from one that isn't it",
                _ => "since a namespace around it doesn't match",
            };
            return Fail<BoundPredicate>(Error(negated.Node.Span, $"'{written}not({inner}){close}' would hold for almost every symbol, {why}; write '{fix}'"));
        }

        /// <summary>
        /// An error for `any(…)` among the alternatives inside another `any(…)`, which takes the
        /// same types without it; null when there is none.
        /// </summary>
        internal static Problem? CheckNestedAny(NosfyGrammar.SymbolTestSyntax operand)
        {
            if (operand.SymbolAlts.FirstOrDefault(alt => Inner(alt) != null) is not { } nested)
            {
                return null;
            }

            var types = string.Join("|", Flat(operand).Select(alt => EffectBinder.Written(alt.Node)));
            return Error(nested.Node.Span, $"'any()' takes derived types already, so an 'any()' inside it says no more; write 'any({types})'");

            static NosfyGrammar.SymbolTestSyntax? Inner(NosfyGrammar.SymbolAltSyntax alt) =>
                alt.Choice?.Value is NosfyGrammar.AnySymbolSymbolAltSyntax { SymbolTest: { } inner } ? inner : null;

            static IEnumerable<NosfyGrammar.SymbolAltSyntax> Flat(NosfyGrammar.SymbolTestSyntax test) =>
                test.SymbolAlts.SelectMany(alt => Inner(alt) is { } inner ? Flat(inner) : new[] { alt });
        }

        /// <summary>The values after a key, as in `modifier=static|const`, as written.</summary>
        internal static IEnumerable<string> KeyValuesOf(NosfyGrammar.Node values, NosfyGrammar.Kind kind) =>
            values.Children.OfType<NosfyGrammar.Node>().Where(n => n.Kind == kind).Select(n => n.Words());

        private static Bound<BoundPredicate> Of(BoundPredicate predicate) => Bound<BoundPredicate>.Of(predicate);

        private static BoundPredicate Not(BoundPredicate predicate) => new BoundNotPredicate(predicate);

        /// <summary>Alternatives: one holds.</summary>
        private static BoundPredicate AnyOf(IEnumerable<BoundPredicate> alternatives)
        {
            var all = alternatives.ToImmutableArray();
            return all.Length == 1 ? all[0] : new BoundOrPredicate(all);
        }

        /// <summary>
        /// A value has no spaces outside brackets: an error at the first gap between two of a
        /// filter's tokens, from its key to its value's end, outside `&lt;…&gt;` and `(…)`; null
        /// when there is none.
        /// </summary>
        internal static Problem? CheckSpacing(NosfyGrammar.Node node)
        {
            var depth = 0;
            Token? previous = null;
            foreach (var leaf in Leaves(node))
            {
                var token = leaf.Token;
                if (token.Kind is TokenKind.Newline or TokenKind.Indent or TokenKind.Dedent || token.Span.Length == 0)
                {
                    continue;
                }

                // The lexer reports the spaces around a '|', which may end a line the value continues on.
                if (previous is { } before && depth == 0 && before.Span.End < token.Span.Start && before.Text != "|" && token.Text != "|")
                {
                    return Error(TextSpan.FromBounds(before.Span.End, token.Span.Start), $"A value has no spaces outside brackets; write '{Joined(node)}'");
                }

                depth += token.Text is "<" or "(" ? 1 : token.Text is ">" or ")" ? -1 : 0;
                previous = token;
            }

            return null;
        }

        /// <summary>A filter as written without spaces outside brackets, as in "return=any(System.Threading.Tasks.Task)".</summary>
        private static string Joined(NosfyGrammar.Node node)
        {
            var text = new System.Text.StringBuilder();
            var depth = 0;
            string? previous = null;
            foreach (var leaf in Leaves(node))
            {
                var token = leaf.Token.Kind switch
                {
                    TokenKind.String => "\"" + leaf.Token.Text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
                    _ => leaf.Token.Text,
                };
                if (token.Length == 0)
                {
                    continue;
                }

                if (depth > 0 && previous == ",")
                {
                    text.Append(' ');
                }

                text.Append(token);
                depth += token is "<" or "(" ? 1 : token is ">" or ")" ? -1 : 0;
                previous = token;
            }

            return text.ToString();
        }

        /// <summary>
        /// A name: a symbol's full name, a pattern with wildcards, or a single name, which is a
        /// selector, an alias, or a C# type keyword. A parameter list after it tests the member's
        /// parameters too.
        /// </summary>
        private Bound<BoundPredicate> BindNameRef(NosfyGrammar.PatternSyntax pattern, NosfyGrammar.ParametersSyntax? parameters, ValuePlace place)
        {
            var name = BindName(pattern, place);
            return parameters == null ? name : name.Zip(BindParameters(parameters), (symbol, list) => All(ImmutableArray.Create(symbol, list)));
        }

        private Bound<BoundPredicate> BindName(NosfyGrammar.PatternSyntax pattern, ValuePlace place)
        {
            var parts = pattern.PatternParts;
            if (parts.Count == 1)
            {
                switch (parts[0].Choice)
                {
                    case NosfyGrammar.OneSegmentPatternPartSyntax or NosfyGrammar.AnySegmentsPatternPartSyntax:
                        var wildcard = FirstToken(parts[0].Node);
                        return Fail<BoundPredicate>(Error(wildcard.Span, $"'{wildcard.Text}' needs a dotted name, as in 'Contoso.{wildcard.Text}'; write 'any' to match every symbol"));
                    case NosfyGrammar.NamePartSyntax { Identifier: { Text: "_" } any, GenericSuffix: null }:
                        // `_` is any type in a type argument or a parameter list only.
                        return Fail<BoundPredicate>(Error(any.Span, "'_' stands for any type in a type argument or a parameter list; for every symbol, write 'any'"));
                    case NosfyGrammar.NamePartSyntax { Identifier: { } single, GenericSuffix: null } part:
                        return BindSingleName(single, part, place);
                    case NosfyGrammar.NamePartSyntax { Identifier: { } single } when !Session.Facts.Aliases.Targets.ContainsKey(single.Text):
                        return Fail<BoundPredicate>(Error(single.Span, $"'{single.Text}' is not qualified; write its full name, as in 'System.Collections.Generic.{pattern}', or shorten it with an alias"));
                }
            }

            if (pattern.HasWildcards)
            {
                return References.BindGlob(pattern);
            }

            return References.BindSymbol(parts.Select(p => p.Choice?.Value).OfType<NosfyGrammar.NamePartSyntax>().ToList(), pattern.Node.Span);
        }

        /// <summary>
        /// A single name: a C# type keyword names that type, an alias the name it stands for, and
        /// any other name is a selector or a typeset. A typeset's value holds no selector, and
        /// `via`, which names a method, takes no typeset.
        /// </summary>
        private Bound<BoundPredicate> BindSingleName(NosfyGrammar.IdentifierToken reference, NosfyGrammar.NamePartSyntax part, ValuePlace place)
        {
            if (ReferenceBinder.CSharpTypeNames.TryGetValue(reference.Text, out var metadataName))
            {
                return Of(new BoundSymbolPredicate(metadataName, reference.Span, ImmutableArray<BoundName>.Empty));
            }

            var aliased = Session.Facts.Aliases.Targets.ContainsKey(reference.Text);
            if (!aliased && place.InTypeset && Session.Facts.Selectors.ByName.ContainsKey(reference.Text))
            {
                return Fail<BoundPredicate>(Error(reference.Span, $"'{reference.Text}' is a selector, which tests filters; a typeset holds type tests only. Write its type test here, or use 'is={reference.Text}' after 'where'"));
            }

            if (place.Key is "via" or "not via" && Session.Facts.Selectors.IsTypeset(reference.Text, Session.Facts.Aliases))
            {
                return Fail<BoundPredicate>(Error(reference.Span, $"'via' names a method; '{reference.Text}' is a set of types"));
            }

            return Selectors.Refer(reference) switch
            {
                (false, _) when aliased =>
                    References.BindSymbol(new[] { part }, reference.Span),
                (false, _) => Fail<BoundPredicate>(Error(reference.Span, UnknownName(reference.Text, place))),
                (true, { } loop) => Of(new BoundSelectorPredicate(reference.Text, reference.Span)).With(loop),
                (true, null) => Of(new BoundSelectorPredicate(reference.Text, reference.Span)),
            };
        }

        /// <summary>
        /// The error for a single name that no selector, typeset or alias declares. Where a type
        /// test goes, it suggests a typeset; a typeset's value holds no selector, so there it
        /// names only typesets and aliases.
        /// </summary>
        private static string UnknownName(string name, ValuePlace place) => place switch
        {
            { InTypeset: true } => $"No typeset or alias is named '{name}'; write a type's full name, as in 'Contoso.Orders.{name}', or declare a typeset, as in 'typeset {name} = Contoso.Orders.A|Contoso.Orders.B'",
            { TestsType: true } => $"No typeset, selector or alias is named '{name}'; write a type's full name, as in 'Contoso.Orders.{name}', or declare a typeset, as in 'typeset {name} = Contoso.Orders.A|Contoso.Orders.B'",
            _ => $"No selector, typeset or alias is named '{name}'; write a symbol's full name, as in 'Contoso.Orders.{name}', or declare a selector, as in 'selector {name} = is=class'",
        };

        /// <summary>
        /// A name in `attribute=`: an attribute type, with the "Attribute" suffix optional, a
        /// pattern with wildcards over the attribute types' names, or a selector over them.
        /// </summary>
        private Bound<BoundPredicate> BindAttributeName(NosfyGrammar.PatternSyntax pattern, ValuePlace place)
        {
            var parts = pattern.PatternParts;
            if (parts.Count == 1 && parts[0].Choice is NosfyGrammar.NamePartSyntax { Identifier: { } single, GenericSuffix: null }
                && !Session.Facts.Aliases.Targets.ContainsKey(single.Text) && single.Text != "_")
            {
                return BindName(pattern, place);
            }

            if (pattern.HasWildcards || parts.Count == 1 && parts[0].Choice is NosfyGrammar.NamePartSyntax { Identifier.Text: "_" })
            {
                return BindName(pattern, place);
            }

            return References.BindAttributeType(pattern).Select(type => (BoundPredicate)new BoundAttributeTypePredicate(type));
        }

        /// <summary>
        /// A parameter list, as in `M(string)` or `parameters=(.., T, ..)`: each entry a type
        /// test, so a C# type keyword stands for its System type, or `..` for any run of
        /// parameters.
        /// </summary>
        private Bound<BoundPredicate> BindParameters(NosfyGrammar.ParametersSyntax parameters) =>
            Bound.All(parameters.Parameters, parameter => parameter.Choice?.Value switch
                {
                    NosfyGrammar.AnyParametersParameterSyntax => Bound<ParameterEntry>.Of(new ParameterEntry(null)),
                    NosfyGrammar.SymbolTestSyntax type => References.BindTypeTest(type, "A parameter list").Select(bound => new ParameterEntry(bound)),
                    _ => Bound<ParameterEntry>.Failed,
                })
                .SelectMany(pattern => pattern.Count > 0 && pattern.All(t => t.Type == null)
                    ? Fail<BoundPredicate>(Error(parameters.Node.Span, "'(..)' holds for every parameter list; leave it out, or list a type to look for, as in '(.., string, ..)'"))
                    : Of(new BoundParametersPredicate(pattern.Select(t => t.Type).ToImmutableArray())));

        /// <summary>A parameter list's entry: a type test, or null for `..`.</summary>
        private readonly record struct ParameterEntry(BoundTypeName? Type);

        /// <summary>`file="G"`, with alternatives: a declaration of the symbol is in a document whose name matches one.</summary>
        private static Bound<BoundPredicate> BindFiles(NosfyGrammar.LiteralsSyntax literals) =>
            Bound.All(literals.Strings, NameBinder.BindFileGlob)
                .Select(globs => globs.Count == 1
                    ? (BoundPredicate)new BoundFilePredicate(globs[0])
                    : new BoundOrPredicate(globs.Select(glob => (BoundPredicate)new BoundFilePredicate(glob)).ToImmutableArray()));

        /// <summary>
        /// `custom=Name` binds to a static method on the generated analyzer's partial class. Its
        /// parameter's type picks what it tests, among those <paramref name="place"/> accepts:
        /// see <see cref="CustomPlaces"/>.
        /// </summary>
        /// <param name="inOr">Whether the filter is a side of `or`, where a Reference custom can't go.</param>
        private Bound<BoundPredicate> BindCustom(NosfyGrammar.IdentifierToken method, CustomPlace place, bool inOr)
        {
            var name = method.Text;
            var accepts = CustomPlaces.Accepts(place);
            if (Session.Customs == null)
            {
                return Of(new BoundCustomPredicate(name, place == CustomPlace.StringContentLine ? CustomForm.StringContent : CustomForm.Symbol, method.Span));
            }

            var overloads = Session.Customs.Find(Session.AnalyzerType, name);
            if (overloads.IsEmpty)
            {
                var signatures = string.Join("' or '", accepts.Select(subject => $"static bool {name}({CustomPlaces.Parameter(subject)})"));
                return Fail<BoundPredicate>(Error(method.Span, $"'custom={name}' calls a static method {name} on the partial class {Session.AnalyzerType}, and it has none; add one such as '{signatures}'"));
            }

            var usable = overloads.Where(o => o.Form is { } f && f != CustomForm.Fix).ToList();
            if (usable.Count == 0)
            {
                return Fail<BoundPredicate>(Error(method.Span, $"'custom={name}' can't call {overloads[0].Signature}; it calls 'static bool {name}(ISymbol symbol)' or 'static bool {name}(Reference reference)', or a 'static Func<ISymbol, bool> {name}(Compilation compilation)' or 'static Func<Reference, bool> {name}(Compilation compilation)' that returns the test"));
            }

            var fitting = usable.Where(o => accepts.Contains(CustomPlaces.SubjectOf(o.Form!.Value))).ToList();
            if (fitting.Count == 0)
            {
                var takes = CustomPlaces.SubjectOf(usable[0].Form!.Value);
                return Fail<BoundPredicate>(Error(method.Span, $"'custom={name}' takes {CustomPlaces.Article(takes)}; {CustomPlaces.Why(place)}"));
            }

            if (fitting.Select(o => CustomPlaces.SubjectOf(o.Form!.Value)).Distinct().Count() > 1)
            {
                return Fail<BoundPredicate>(Error(method.Span, $"'custom={name}' has overloads for {string.Join(" and ", fitting.Select(o => CustomPlaces.TypeName(CustomPlaces.SubjectOf(o.Form!.Value))).Distinct())}, and here it could call either; keep one, or give them different names"));
            }

            if (fitting.Count > 1)
            {
                return Fail<BoundPredicate>(Error(method.Span, $"'custom={name}' could call more than one overload of {name} ({string.Join(", ", fitting.Select(u => u.Signature))}); keep one"));
            }

            var form = fitting[0].Form!.Value;
            if (inOr && CustomPlaces.SubjectOf(form) == CustomSubject.Reference)
            {
                return Fail<BoundPredicate>(Error(method.Span, $"'custom={name}' takes a Reference, so it can't be a side of 'or'; for either, use a 'case' for each"));
            }

            return Of(new BoundCustomPredicate(name, form, method.Span));
        }

        /// <summary>The tests that are there, joined by AND: `any` for none, the test itself for one.</summary>
        public static BoundPredicate All(ImmutableArray<BoundPredicate> tests)
        {
            var present = tests.SelectMany(t => t is BoundAndPredicate and ? and.Operands : ImmutableArray.Create(t)).ToImmutableArray();
            return present.Length switch
            {
                0 => new BoundKeywordPredicate("any"),
                1 => present[0],
                _ => new BoundAndPredicate(present),
            };
        }

        /// <summary>Whether the parser stopped partway through a node; its error is already reported.</summary>
        private static bool Broken(NosfyGrammar.Node node) => node.ErrorAtEnd() != null || Failed(node);
    }

    /// <summary>A line of filters, with the lines indented under it.</summary>
    /// <param name="Place">Where a `custom=` on the line may stand; null for the place of the lines it is bound with.</param>
    internal readonly record struct FilterLine(NosfyGrammar.FiltersSyntax Filters, CustomPlace? Place = null);

    /// <summary>Where a value that tests a symbol stands, which decides what it may hold.</summary>
    /// <param name="Key">The key or function before it, for errors, as in "return=".</param>
    /// <param name="TestsType">Whether it tests a type, so a member kind or a parameter list is an error.</param>
    /// <param name="TestsAttribute">Whether it tests an attribute's type, so a name may leave out the "Attribute" suffix.</param>
    /// <param name="InTypeset">Whether it is in a typeset's value, which holds no selector and no kind of member.</param>
    /// <param name="InScan">Whether it is in a filter under a scan's `on`, where a type variable binds as a whole type argument.</param>
    internal readonly record struct ValuePlace(string Key, bool TestsType, bool TestsAttribute, bool InTypeset = false, bool InScan = false)
    {
        /// <summary>A typeset's value, after its '='.</summary>
        public static ValuePlace Typeset => new ValuePlace("typeset", true, false, true);

        public static ValuePlace Symbol(string key) => new ValuePlace(key, false, false);

        public static ValuePlace Type(string key) => new ValuePlace(key, true, false);

        public static ValuePlace Attribute(string key) => new ValuePlace(key, true, true);
    }

    /// <summary>What a `custom=` method tests, by its parameter's type.</summary>
    internal enum CustomSubject
    {
        /// <summary>An ISymbol.</summary>
        Symbol,

        /// <summary>A Reference: the occurrence itself.</summary>
        Reference,

        /// <summary>A StringContent: a line of a string's contents.</summary>
        StringContent,
    }

    /// <summary>Where a filter stands, which decides what a `custom=` there may take.</summary>
    internal enum CustomPlace
    {
        /// <summary>The line of `forbid reference` and an unindented `where` under it.</summary>
        ReferenceLine,

        /// <summary>The line of `forbid conversion` and an unindented `where` under it.</summary>
        ConversionLine,

        /// <summary>A `where` under `on`.</summary>
        On,

        /// <summary>A `where` under a scan's `on`, which binds the scan's type variable.</summary>
        ScanOn,

        /// <summary>A `where` under `inside`.</summary>
        Inside,

        /// <summary>A `where` under `not inside`.</summary>
        NotInside,

        /// <summary>A `where` under `via`.</summary>
        Via,

        /// <summary>A `where` under `not via`.</summary>
        NotVia,

        /// <summary>An unindented `where` of a declaration part.</summary>
        PartOwner,

        /// <summary>A selector.</summary>
        Selector,

        /// <summary>An unindented `where` under `forbid string_content`.</summary>
        StringContentLine,
    }

    /// <summary>
    /// The types a `custom=` accepts in each place. Every check and error is built from this
    /// table, so a later occurrence type is one more entry.
    /// </summary>
    internal static class CustomPlaces
    {
        private static readonly ImmutableArray<CustomSubject> SymbolOnly = ImmutableArray.Create(CustomSubject.Symbol);

        private static readonly ImmutableArray<CustomSubject> SymbolOrReference = ImmutableArray.Create(CustomSubject.Symbol, CustomSubject.Reference);

        private static readonly ImmutableArray<CustomSubject> StringContentOnly = ImmutableArray.Create(CustomSubject.StringContent);

        public static ImmutableArray<CustomSubject> Accepts(CustomPlace place) => place switch
        {
            CustomPlace.ReferenceLine => SymbolOrReference,
            CustomPlace.StringContentLine => StringContentOnly,
            _ => SymbolOnly,
        };

        /// <summary>Why a place takes what it does, for the error when a method takes something else.</summary>
        public static string Why(CustomPlace place) => place switch
        {
            CustomPlace.Selector => "a selector tests a symbol, so it takes an ISymbol",
            CustomPlace.Inside => "under 'inside' it tests each declaration around the occurrence, so it takes an ISymbol",
            CustomPlace.NotInside => "under 'not inside' it tests each declaration around the occurrence, so it takes an ISymbol",
            CustomPlace.On => "under 'on' it tests the declaration that owns the part, so it takes an ISymbol",
            CustomPlace.ScanOn => "under a scan's 'on' it tests each declaration the scan reads, so it takes an ISymbol",
            CustomPlace.PartOwner => "an unindented 'where' of a part tests the declaration that owns it, so it takes an ISymbol",
            CustomPlace.Via => "under 'via' it tests the member the value is passed to, so it takes an ISymbol",
            CustomPlace.NotVia => "under 'not via' it tests the member the value is passed to, so it takes an ISymbol",
            CustomPlace.ConversionLine => "the lines of a 'conversion' test the value's type, so it takes an ISymbol",
            CustomPlace.StringContentLine => "an unindented 'where' of 'string_content' tests the line, so it takes a StringContent",
            _ => "here it takes an ISymbol or a Reference",
        };

        public static CustomSubject SubjectOf(CustomForm form) => form switch
        {
            CustomForm.Reference or CustomForm.ReferenceSetup => CustomSubject.Reference,
            CustomForm.StringContent or CustomForm.StringContentSetup => CustomSubject.StringContent,
            _ => CustomSubject.Symbol,
        };

        public static string Parameter(CustomSubject subject) => subject switch
        {
            CustomSubject.Reference => "Reference reference",
            CustomSubject.StringContent => "StringContent content",
            _ => "ISymbol symbol",
        };

        public static string TypeName(CustomSubject subject) => subject switch
        {
            CustomSubject.Reference => "Reference",
            CustomSubject.StringContent => "StringContent",
            _ => "ISymbol",
        };

        public static string Article(CustomSubject subject) => subject switch
        {
            CustomSubject.Reference => "a Reference",
            CustomSubject.StringContent => "a StringContent",
            _ => "an ISymbol",
        };
    }
}
