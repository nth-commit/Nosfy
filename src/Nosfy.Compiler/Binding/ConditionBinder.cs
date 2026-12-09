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
    /// Binds tests: the lines of a selector, of an occurrence and of a clause, each with the lines
    /// indented under it, and the operands of `not`, `or`, `either`, `except`, `base`, `any`,
    /// `declared in` and `returns`.
    /// </summary>
    internal sealed class ConditionBinder : SectionBinder
    {
        public ConditionBinder(BindSession session)
            : base(session)
        {
        }

        /// <summary>
        /// Lines that all hold, as under a line or in a selector. A line the parser couldn't read,
        /// or read out of place, has its error already, and fails the lines. Lines that are each a
        /// lone name test join into one test of the name, since the prefix and suffix come off
        /// before the capitalization is checked.
        /// </summary>
        public Bound<BoundPredicate> BindLines(IReadOnlyList<NosfyGrammar.BlockLine> lines, ConditionContext context) =>
            BindJoined(
                    lines,
                    line => line.Value is NosfyGrammar.LineSyntax { Broken: false, Block: null } read ? NameTestOf(read.Tests) : null,
                    line => line.Value is NosfyGrammar.LineSyntax { Broken: false } read ? BindLine(read, context) : Bound<BoundPredicate>.Failed)
                .Select(All);

        /// <summary>
        /// A line: its tests, joined by `or`, and the lines indented under it, which refine it. A
        /// line that ends in `either` or `except` takes the lines under it as the alternatives.
        /// </summary>
        public Bound<BoundPredicate> BindLine(NosfyGrammar.LineSyntax line, ConditionContext context) =>
            line.Broken || line.Tests is not { } tests ? Bound<BoundPredicate>.Failed : BindLine(tests, line.Block?.Lines, context);

        /// <summary>Tests and the lines indented under them, as a line or an occurrence has.</summary>
        /// <param name="under">The lines under the tests; null for none.</param>
        public Bound<BoundPredicate> BindLine(NosfyGrammar.TestsSyntax tests, IReadOnlyList<NosfyGrammar.BlockLine>? under, ConditionContext context)
        {
            var block = under ?? Array.Empty<NosfyGrammar.BlockLine>();
            if (tests.Tests.Count == 1 && TakesBlock(tests.Tests[0]))
            {
                return BindTest(tests.Tests[0], context, under);
            }

            var own = BindTests(tests, context);
            if (block.Count == 0)
            {
                return own;
            }

            // A lone name test on the line joins the name tests under it.
            if (NameTestOf(tests) != null)
            {
                return BindJoined(
                        new[] { (NosfyGrammar.BlockLine?)null }.Concat(block.Select(l => (NosfyGrammar.BlockLine?)l)).ToList(),
                        l => l == null ? NameTestOf(tests) : l.Value is NosfyGrammar.LineSyntax { Broken: false, Block: null } read ? NameTestOf(read.Tests) : null,
                        l => l == null ? own : l.Value is NosfyGrammar.LineSyntax { Broken: false } read ? BindLine(read, context) : Bound<BoundPredicate>.Failed)
                    .Select(All);
            }

            return own.Zip(BindLines(block, context), (first, rest) => All(ImmutableArray.Create(first, rest)));
        }

        /// <summary>
        /// Tests joined by `or`, on one line. Each side is one test, so tests that share a line
        /// can't be one: `method or property not modifier=static` would read two ways. `either`
        /// and `except` take lines of their own.
        /// </summary>
        public Bound<BoundPredicate> BindTests(NosfyGrammar.TestsSyntax tests, ConditionContext context) => BindChain(tests.Tests, context);

        /// <summary>
        /// Alternatives joined by `or`. A `base`, `any`, `returns` or `declared in` takes the rest of
        /// the line as its operand, as a clause word does, so `base A or B` is `base (A or B)`.
        /// </summary>
        private Bound<BoundPredicate> BindChain(IReadOnlyList<NosfyGrammar.TestSyntax> tests, ConditionContext context)
        {
            if (tests.Count == 1)
            {
                return BindTest(tests[0], context, block: null);
            }

            var problems = tests.Where(TakesBlock)
                .Select(test => Error(BlockTaker(test).Node.Span, $"'{FirstToken(BlockTaker(test).Node).Text}' takes its alternatives on the lines indented under it, so it can't be one side of 'or'; put the other tests among them"))
                .ToList();
            problems.AddRange(tests.Where(test => HeaderOf(test) is { } header && header.HeaderItems.Count > 0)
                .Select(test => Error(test.Node.Span, "'or' joins single tests, and this side has several; for alternatives of several tests each, write 'either' with one alternative on each line under it")));
            if (problems.Count > 0)
            {
                return Fail<BoundPredicate>(problems);
            }

            // The first test whose operand reaches to the end of the line takes the alternatives after it.
            var reach = -1;
            for (var i = 0; i < tests.Count - 1 && reach < 0; i++)
            {
                reach = Reacher(tests[i]) != null ? i : -1;
            }

            var own = reach < 0 ? tests : tests.Take(reach + 1).ToList();
            var rest = reach < 0 ? null : tests.Skip(reach + 1).ToList();
            // Each side is a test of its own: `prefix="I" or suffix="Service"` holds for either name.
            return Bound.All(own, test => BindTest(test, context, block: null, rest: reach >= 0 && test == tests[reach] ? rest : null))
                .Select(bound => bound.ToImmutableArray())
                .Select(operands => operands.Length == 1 ? operands[0] : (BoundPredicate)new BoundOrPredicate(operands));
        }

        /// <summary>
        /// The keyword test at the end of a test's chain of keywords that take an operand, which
        /// takes the rest of an `or` chain: `base` in `not base A`. Null when the test ends in
        /// anything else.
        /// </summary>
        private static NosfyGrammar.TestSyntax? Reacher(NosfyGrammar.TestSyntax test) => test.Choice?.Value switch
        {
            NosfyGrammar.NotTestTestSyntax { Test: { } operand } => Reacher(operand),
            NosfyGrammar.BaseTestTestSyntax { Test: { } operand } => Reacher(operand) ?? test,
            NosfyGrammar.AnyTestTestSyntax { Test: { } operand } => Reacher(operand) ?? test,
            NosfyGrammar.DeclaredInTestTestSyntax { Test: { } operand } => Reacher(operand) ?? test,
            NosfyGrammar.ReturnsTestTestSyntax { Test: { } operand } => Reacher(operand) ?? test,
            _ => null,
        };

        /// <summary>
        /// The operand of a keyword that takes one, with the alternatives after it on the line. The
        /// innermost keyword takes them: `base any A or B` is `base (any (A or B))`.
        /// </summary>
        private Bound<BoundPredicate> BindOperand(NosfyGrammar.TestSyntax keyword, NosfyGrammar.TestSyntax operand, IReadOnlyList<NosfyGrammar.BlockLine>? block, IReadOnlyList<NosfyGrammar.TestSyntax>? rest)
        {
            var word = FirstToken(keyword.Node).Text;
            var phrase = word == "declared" ? "declared in" : word;

            // `base not X` holds for almost every type, since `object` is a base that isn't X, as
            // `inside not X` holds almost everywhere. `returns not X` tests one type, so it may.
            if (word != "returns")
            {
                var operands = Reacher(operand) != null ? new[] { operand } : new[] { operand }.Concat(rest ?? Array.Empty<NosfyGrammar.TestSyntax>());
                var negated = operands.Where(test => test.Choice?.Value is NosfyGrammar.NotTestTestSyntax)
                    .Select(test => Error(FirstToken(test.Node).Span, NegatedOperand(phrase)))
                    .ToList();
                if (negated.Count > 0)
                {
                    return Fail<BoundPredicate>(negated);
                }
            }

            if (rest == null || rest.Count == 0)
            {
                return BindTest(operand, ConditionContext.Symbol, block);
            }

            if (Reacher(operand) != null)
            {
                return BindTest(operand, ConditionContext.Symbol, block, rest);
            }

            var repeated = rest.Where(test => FirstToken(test.Node).Text == word)
                .Select(test => Error(FirstToken(test.Node).Span, $"'{phrase}' takes every test after it on the line, so write it once, as in '{phrase} A or B'"))
                .ToList();
            return repeated.Count > 0
                ? Fail<BoundPredicate>(repeated)
                : BindChain(new[] { operand }.Concat(rest).ToList(), ConditionContext.Symbol);
        }

        /// <summary>The error for a `not` in the operand of `base`, `any` or `declared in`.</summary>
        private static string NegatedOperand(string phrase) => phrase switch
        {
            "base" => "'base not X' would hold for almost every type, since 'object' is a base that isn't X; 'base' takes every test after it on the line, so to test that no base is X, write 'not base X'",
            "any" => "'any not X' would hold for almost every type, since every type is or derives from one that isn't X; 'any' takes every test after it on the line, so to test that a type is neither X nor derived from it, write 'not any X'",
            _ => "'declared in not X' would hold for almost every symbol, since a namespace around it doesn't match; 'declared in' takes every test after it on the line, so to test that no container is X, write 'not declared in X'",
        };

        /// <summary>Whether a test ends in `either` or `except`, so it takes the lines under its line.</summary>
        public static bool TakesBlock(NosfyGrammar.TestSyntax test) => BlockTaker(test).Choice?.Value is NosfyGrammar.EitherTestTestSyntax or NosfyGrammar.ExceptTestTestSyntax;

        /// <summary>The test at the end of a chain of keywords that take a test, as `returns either` ends in `either`.</summary>
        private static NosfyGrammar.TestSyntax BlockTaker(NosfyGrammar.TestSyntax test) => test.Choice?.Value switch
        {
            NosfyGrammar.NotTestTestSyntax { Test: { } operand } => BlockTaker(operand),
            NosfyGrammar.BaseTestTestSyntax { Test: { } operand } => BlockTaker(operand),
            NosfyGrammar.AnyTestTestSyntax { Test: { } operand } => BlockTaker(operand),
            NosfyGrammar.DeclaredInTestTestSyntax { Test: { } operand } => BlockTaker(operand),
            NosfyGrammar.ReturnsTestTestSyntax { Test: { } operand } => BlockTaker(operand),
            _ => test,
        };

        /// <summary>A test the engine can run.</summary>
        /// <param name="block">The lines under the test's line, for an `either` or `except` at its end; null for none.</param>
        /// <param name="rest">The alternatives after the test on its line, which its innermost `base`, `any`, `returns` or `declared in` takes; null for none.</param>
        public Bound<BoundPredicate> BindTest(NosfyGrammar.TestSyntax test, ConditionContext context, IReadOnlyList<NosfyGrammar.BlockLine>? block, IReadOnlyList<NosfyGrammar.TestSyntax>? rest = null)
        {
            var failed = Bound<BoundPredicate>.Failed;
            var span = test.Node.Span;
            return test.Choice?.Value switch
            {
                NosfyGrammar.NotTestTestSyntax { Test.Choice.Value: NosfyGrammar.DeclarationHeaderSyntax header } => BindHeader(header, notFirst: true),
                NosfyGrammar.NotTestTestSyntax { Test: { } operand } => BindTest(operand, context, block, rest).Select(bound => (BoundPredicate)new BoundNotPredicate(bound)),
                NosfyGrammar.EitherTestTestSyntax => BindAlternatives(test, block, context).Select(operands => (BoundPredicate)new BoundOrPredicate(operands)),
                NosfyGrammar.ExceptTestTestSyntax => BindAlternatives(test, block, context).Select(operands => (BoundPredicate)new BoundNotPredicate(new BoundOrPredicate(operands))),
                NosfyGrammar.BaseTestTestSyntax { Test: { } operand } => BindOperand(test, operand, block, rest).Select(bound => (BoundPredicate)new BoundRelationPredicate(BoundRelation.Base, bound)),
                NosfyGrammar.AnyTestTestSyntax { Test: null } => Of(new BoundKeywordPredicate("any")),
                NosfyGrammar.AnyTestTestSyntax { Test: { } operand } => BindOperand(test, operand, block, rest)
                    .Select(bound => (BoundPredicate)new BoundOrPredicate(ImmutableArray.Create(bound, (BoundPredicate)new BoundRelationPredicate(BoundRelation.Base, bound)))),
                NosfyGrammar.DeclaredInTestTestSyntax { Test: { } operand } => BindOperand(test, operand, block, rest).Select(bound => (BoundPredicate)new BoundDeclaredInPredicate(bound)),
                NosfyGrammar.ReturnsTestTestSyntax { Test: { } operand } => BindOperand(test, operand, block, rest).Select(bound => (BoundPredicate)new BoundRelationPredicate(BoundRelation.Returns, bound)),
                NosfyGrammar.CustomTestTestSyntax { Identifier: { } method } => BindCustom(method, context),
                NosfyGrammar.ExpressionTestTestSyntax => Fail<BoundPredicate>(Error(span, context.Place == ConditionPlace.Around
                    ? "'expression' stands alone on an 'inside' or 'outside' line; put the other tests on a clause line of their own"
                    : "'expression' is a place an occurrence can be written in, so it goes after a clause: 'inside expression' or 'outside expression'")),
                NosfyGrammar.DeclarationHeaderSyntax header => BindHeader(header, notFirst: false),
                NosfyGrammar.NameRefTestSyntax { Pattern: { } pattern } reference => BindNameRef(pattern, reference.Parameters),
                _ => failed,
            };
        }

        private static Bound<BoundPredicate> Of(BoundPredicate predicate) => Bound<BoundPredicate>.Of(predicate);

        /// <summary>The values after a key, as in `modifier=static|const`, as written.</summary>
        internal static IEnumerable<string> KeyValuesOf(NosfyGrammar.Node values, NosfyGrammar.Kind kind) =>
            values.Children.OfType<NosfyGrammar.Node>().Where(n => n.Kind == kind).Select(n => n.Words());

        /// <summary>Alternatives after a key, as in `modifier=static|const`: one holds.</summary>
        private static BoundPredicate AnyOf(IEnumerable<BoundPredicate> alternatives)
        {
            var all = alternatives.ToImmutableArray();
            return all.Length == 1 ? all[0] : new BoundOrPredicate(all);
        }

        /// <summary>The lines under an `either` or `except`: one alternative each, refined by the lines under it.</summary>
        private Bound<ImmutableArray<BoundPredicate>> BindAlternatives(NosfyGrammar.TestSyntax test, IReadOnlyList<NosfyGrammar.BlockLine>? block, ConditionContext context)
        {
            if (block == null)
            {
                return Fail<ImmutableArray<BoundPredicate>>(Error(test.Node.Span, $"'{FirstToken(test.Node).Text}' takes its alternatives on the lines indented under it, one per line"));
            }

            // Each line is an alternative of its own, name tests included.
            return Bound.All(block, line => line.Value is NosfyGrammar.LineSyntax { Broken: false } read ? BindLine(read, context) : Bound<BoundPredicate>.Failed)
                .Select(bound => bound.ToImmutableArray());
        }

        /// <summary>
        /// Tests that share a line: kinds, attributes, `modifier=`, `access=`, `file=` and the
        /// facets of one name, each of which holds. A `not` takes the one test after it, or all of
        /// a name's facets, which stand side by side. A parameter list after them goes with the
        /// last test.
        /// </summary>
        /// <param name="notFirst">Whether a `not` stands before the first test, as the parser reads `not class modifier=static`.</param>
        private Bound<BoundPredicate> BindHeader(NosfyGrammar.DeclarationHeaderSyntax header, bool notFirst)
        {
            var items = new List<(bool Not, NosfyGrammar.HeaderPartSyntax Part)>();
            if (header.HeaderPart is { } first)
            {
                items.Add((notFirst, first));
            }

            items.AddRange(header.HeaderItems.Where(i => i.HeaderPart != null).Select(i => (i.Not, i.HeaderPart!)));

            // Side by side, a name's facets are one test.
            var groups = new List<(bool Not, List<NosfyGrammar.HeaderPartSyntax> Parts)>();
            var problems = new List<Problem>();
            var named = false;
            foreach (var (not, part) in items)
            {
                var grouped = part.Choice?.Value is NosfyGrammar.FacetGroupHeaderPartHeaderPartSyntax;
                var facet = grouped || part.Choice?.Value is NosfyGrammar.FacetSyntax;
                var previous = groups.Count > 0 ? groups[groups.Count - 1] : default;
                if (grouped && !not)
                {
                    problems.Add(Error(part.Node.Span, "Parentheses hold a name's facets after 'not'; without 'not', write the facets side by side"));
                }

                if (!grouped && facet && groups.Count > 0 && previous.Parts[previous.Parts.Count - 1].Choice?.Value is NosfyGrammar.FacetSyntax)
                {
                    if (not)
                    {
                        problems.Add(Error(part.Node.Span, $"'not' takes all of a name's facets, so it goes before them, with the facets in parentheses: 'not ({string.Join(" ", previous.Parts.Append(part).Select(p => EffectBinder.Written(p.Node)))})'"));
                    }

                    previous.Parts.Add(part);
                    continue;
                }

                if (facet && named)
                {
                    // Two negated name tests mean "neither", which one 'not (…)' can't say: it would mean "not both".
                    var negatedBefore = groups.Any(g => g.Not && g.Parts[0].Choice?.Value is NosfyGrammar.FacetSyntax or NosfyGrammar.FacetGroupHeaderPartHeaderPartSyntax);
                    problems.Add(Error(part.Node.Span, not || negatedBefore
                        ? $"A line holds one name test; to exclude names that match either, put this one on a line of its own, as '{(not ? "not " : "")}{EffectBinder.Written(part.Node)}'"
                        : "A name's facets are one test, so they stand side by side on the line"));
                }

                named |= facet;
                groups.Add((not, new List<NosfyGrammar.HeaderPartSyntax> { part }));
            }

            // `not` before several facets would read as negating the first alone.
            problems.AddRange(groups.Where(g => g.Not && g.Parts.Count > 1 && !g.Parts.Skip(1).Any(p => items.Any(i => i.Not && i.Part == p)))
                .Select(g => Error(TextSpan.FromBounds(g.Parts[0].Node.Span.Start, g.Parts[g.Parts.Count - 1].Node.Span.End),
                    $"'not' takes all of a name's facets, so they go in parentheses after it: 'not ({string.Join(" ", g.Parts.Select(p => EffectBinder.Written(p.Node)))})'")).ToList());
            if (problems.Count > 0)
            {
                return Fail<BoundPredicate>(problems);
            }

            return Bound.All(Enumerable.Range(0, groups.Count).ToList(), i =>
                {
                    var (not, parts) = groups[i];
                    var bound = BindHeaderGroup(parts);
                    if (i == groups.Count - 1 && header.Parameters is { } parameters)
                    {
                        bound = bound.Zip(BindParameters(parameters), (test, list) => All(ImmutableArray.Create(test, list)));
                    }

                    return not ? bound.Select(test => (BoundPredicate)new BoundNotPredicate(test)) : bound;
                })
                .Select(bound => All(bound.ToImmutableArray()));
        }

        /// <summary>One test of a shared line: a kind, an attribute, a key's values, or a name's facets.</summary>
        private Bound<BoundPredicate> BindHeaderGroup(IReadOnlyList<NosfyGrammar.HeaderPartSyntax> parts)
        {
            var part = parts[0];
            return part.Choice?.Value switch
            {
                NosfyGrammar.FacetGroupHeaderPartHeaderPartSyntax group => NameBinder.BindNameShape(group.Facets.ToList()).Select(shape => (BoundPredicate)new BoundNamePredicate(shape)),
                NosfyGrammar.FacetSyntax => NameBinder.BindNameShape(parts.Select(p => p.Choice?.Value).OfType<NosfyGrammar.FacetSyntax>().ToList()).Select(shape => (BoundPredicate)new BoundNamePredicate(shape)),
                NosfyGrammar.AttributeHeaderPartHeaderPartSyntax { TypeRef: { } type } => References.BindAttributeType(type).Select(bound => (BoundPredicate)new BoundAttributePredicate(bound)),
                NosfyGrammar.ModifierHeaderPartHeaderPartSyntax { Modifiers: { } modifiers } => Of(AnyOf(KeyValuesOf(modifiers.Node, NosfyGrammar.Kind.ModifierKeyword).Select(m => (BoundPredicate)new BoundModifierPredicate(m)))),
                NosfyGrammar.AccessHeaderPartHeaderPartSyntax { Accesses: { } accesses } => Of(AnyOf(KeyValuesOf(accesses.Node, NosfyGrammar.Kind.Access).Select(a => (BoundPredicate)new BoundKeywordPredicate(a)))),
                NosfyGrammar.FileHeaderPartHeaderPartSyntax { Literals: { } literals } => BindFiles(literals),
                NosfyGrammar.SymbolKind => Of(new BoundKeywordPredicate(part.Node.Words())),
                _ => Bound<BoundPredicate>.Failed,
            };
        }

        /// <summary>The shared line a test is, with or without a `not` before it; null for any other test.</summary>
        private static NosfyGrammar.DeclarationHeaderSyntax? HeaderOf(NosfyGrammar.TestSyntax test) => test.Choice?.Value switch
        {
            NosfyGrammar.DeclarationHeaderSyntax header => header,
            NosfyGrammar.NotTestTestSyntax { Test.Choice.Value: NosfyGrammar.DeclarationHeaderSyntax header } => header,
            _ => null,
        };

        /// <summary>The facets of a test that is one name test and nothing else; null for any other test.</summary>
        private static IReadOnlyList<NosfyGrammar.FacetSyntax>? FacetsOf(NosfyGrammar.TestSyntax test)
        {
            if (test.Choice?.Value is not NosfyGrammar.DeclarationHeaderSyntax { Parameters: null } header
                || header.HeaderPart?.Choice?.Value is not NosfyGrammar.FacetSyntax first
                || header.HeaderItems.Any(i => i.Not || i.HeaderPart?.Choice?.Value is not NosfyGrammar.FacetSyntax))
            {
                return null;
            }

            return new[] { first }.Concat(header.HeaderItems.Select(i => (NosfyGrammar.FacetSyntax)i.HeaderPart!.Choice!.Value.Value!)).ToList();
        }

        /// <summary>
        /// A name: a symbol's full name, a pattern with wildcards, or a single name, which is a
        /// selector, an alias, or a C# type keyword. A parameter list after it tests the member's
        /// parameters too.
        /// </summary>
        private Bound<BoundPredicate> BindNameRef(NosfyGrammar.PatternSyntax pattern, NosfyGrammar.ParametersSyntax? parameters)
        {
            var name = BindName(pattern);
            return parameters == null ? name : name.Zip(BindParameters(parameters), (symbol, list) => All(ImmutableArray.Create(symbol, list)));
        }

        private Bound<BoundPredicate> BindName(NosfyGrammar.PatternSyntax pattern)
        {
            var parts = pattern.PatternParts;
            if (parts.Count == 1)
            {
                switch (parts[0].Choice)
                {
                    case NosfyGrammar.OneSegmentPatternPartSyntax or NosfyGrammar.AnySegmentsPatternPartSyntax:
                        var wildcard = FirstToken(parts[0].Node);
                        return Fail<BoundPredicate>(Error(wildcard.Span, $"'{wildcard.Text}' needs a dotted name, as in 'Contoso.{wildcard.Text}'; write 'any' to match every symbol"));
                    case NosfyGrammar.NamePartSyntax { Identifier: { } single, GenericSuffix: null } part:
                        return BindSingleName(single, part);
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

        /// <summary>A single name: a C# type keyword names that type, an alias the name it stands for, and any other name is a selector.</summary>
        private Bound<BoundPredicate> BindSingleName(NosfyGrammar.IdentifierToken reference, NosfyGrammar.NamePartSyntax part)
        {
            if (ReferenceBinder.CSharpTypeNames.TryGetValue(reference.Text, out var metadataName))
            {
                return Of(new BoundSymbolPredicate(metadataName, reference.Span, ImmutableArray<BoundName>.Empty));
            }

            return Selectors.Refer(reference) switch
            {
                (false, _) when Session.Facts.Aliases.Targets.ContainsKey(reference.Text) =>
                    References.BindSymbol(new[] { part }, reference.Span),
                (false, _) => Fail<BoundPredicate>(Error(reference.Span, $"No selector or alias is named '{reference.Text}'; write a symbol's full name, as in 'Contoso.Orders.{reference.Text}', or declare a selector, as in 'selector {reference.Text} = class'")),
                (true, { } loop) => Of(new BoundSelectorPredicate(reference.Text, reference.Span)).With(loop),
                (true, null) => Of(new BoundSelectorPredicate(reference.Text, reference.Span)),
            };
        }

        /// <summary>
        /// A parameter list, as in `M(string)` or `M(.., T, ..)`: each entry a type, so a C# type
        /// keyword stands for its System type, or `..` for any run of parameters.
        /// </summary>
        private Bound<BoundPredicate> BindParameters(NosfyGrammar.ParametersSyntax parameters) =>
            Bound.All(parameters.Parameters, parameter => parameter.Choice?.Value switch
                {
                    NosfyGrammar.AnyParametersParameterSyntax => Bound<ParameterEntry>.Of(new ParameterEntry(null)),
                    NosfyGrammar.TypeRefSyntax type => References.BindType(type).Select(bound => new ParameterEntry(bound)),
                    _ => Bound<ParameterEntry>.Failed,
                })
                .SelectMany(pattern => pattern.Count > 0 && pattern.All(t => t.Type == null)
                    ? Fail<BoundPredicate>(Error(parameters.Node.Span, "'(..)' holds for every parameter list; leave it out, or list a type to look for, as in '(.., string, ..)'"))
                    : Of(new BoundParametersPredicate(pattern.Select(t => t.Type).ToImmutableArray())));

        /// <summary>A parameter list's entry: a type, or null for `..`.</summary>
        private readonly record struct ParameterEntry(BoundTypeName? Type);

        /// <summary>`file="G"`, with alternatives: a declaration of the symbol is in a document whose name matches one.</summary>
        private static Bound<BoundPredicate> BindFiles(NosfyGrammar.LiteralsSyntax literals) =>
            Bound.All(literals.Strings, NameBinder.BindFileGlob)
                .Select(globs => globs.Count == 1
                    ? (BoundPredicate)new BoundFilePredicate(globs[0])
                    : new BoundOrPredicate(globs.Select(glob => (BoundPredicate)new BoundFilePredicate(glob)).ToImmutableArray()));

        /// <summary>
        /// `custom Name` binds to a static method on the generated analyzer's partial class, by its
        /// signature. A method that takes a Reference tests a reference, so it can only follow
        /// `where`.
        /// </summary>
        private Bound<BoundPredicate> BindCustom(NosfyGrammar.IdentifierToken method, ConditionContext context)
        {
            var name = method.Text;
            if (Session.Customs == null)
            {
                return Of(new BoundCustomPredicate(name, context.Place == ConditionPlace.Where ? CustomForm.Reference : CustomForm.Symbol, method.Span));
            }

            var overloads = Session.Customs.Find(Session.AnalyzerType, name);
            if (overloads.IsEmpty)
            {
                var signature = context.Place == ConditionPlace.Where ? $"static bool {name}(Reference reference)" : $"static bool {name}(ISymbol symbol)";
                return Fail<BoundPredicate>(Error(method.Span, $"'custom {name}' calls a static method {name} on the partial class {Session.AnalyzerType}, and it has none; add one such as '{signature}'"));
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
            var takesReference = form is CustomForm.Reference or CustomForm.ReferenceSetup;
            if (takesReference && context.Place != ConditionPlace.Where)
            {
                return Fail<BoundPredicate>(Error(method.Span, $"'custom {name}' takes a Reference, which tests the occurrence itself, so it follows 'where', as in 'where custom {name}'; here it tests a symbol, so take an ISymbol instead"));
            }

            if (!takesReference && context.Place == ConditionPlace.Where)
            {
                return Fail<BoundPredicate>(Error(method.Span, $"'where' tests the occurrence itself, so its 'custom {name}' takes a Reference, as in 'static bool {name}(Reference reference)'; to test the referenced symbol, put 'custom {name}' under the occurrence"));
            }

            return Of(new BoundCustomPredicate(name, form, method.Span));
        }

        /// <summary>
        /// Binds operands that all hold, joining the name tests among them into one test, since
        /// the prefix and suffix come off before the capitalization is checked. Alternatives, in
        /// an `or` or under `either` or `except`, stay apart.
        /// </summary>
        /// <param name="facetsOf">The facets of the name test an operand is on its own; null for any other operand.</param>
        private static Bound<ImmutableArray<BoundPredicate>> BindJoined<T>(IReadOnlyList<T> operands, Func<T, IReadOnlyList<NosfyGrammar.FacetSyntax>?> facetsOf, Func<T, Bound<BoundPredicate>> bind)
        {
            // The name tests bind together, where the first of them stands.
            var named = operands.Select((operand, i) => (Facets: facetsOf(operand), Index: i)).Where(o => o.Facets != null).ToList();
            return Bound.All(
                    operands.Where((operand, i) => named.Count == 0 || !named.Any(n => n.Index == i) || named[0].Index == i).ToList(),
                    operand => facetsOf(operand) == null
                        ? bind(operand)
                        : NameBinder.BindNameShape(named.SelectMany(n => n.Facets!).ToList()).Select(shape => (BoundPredicate)new BoundNamePredicate(shape)))
                .Select(bound => bound.ToImmutableArray());
        }

        /// <summary>The facets of a line's tests when they are one name test; null for any other tests.</summary>
        private static IReadOnlyList<NosfyGrammar.FacetSyntax>? NameTestOf(NosfyGrammar.TestsSyntax? tests) =>
            tests is { Tests: { Count: 1 } one } ? FacetsOf(one[0]) : null;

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
    }

    /// <summary>What a test tests, which decides what `custom` may take there.</summary>
    internal enum ConditionPlace
    {
        /// <summary>A symbol: the one a reference refers to, a declaration, or one on its own, as in a selector.</summary>
        Symbol,

        /// <summary>The occurrence itself, after `where`.</summary>
        Where,

        /// <summary>The declarations around the occurrence, after `inside` or `outside`.</summary>
        Around,
    }

    /// <summary>What a test's parent tells it: where it is.</summary>
    internal readonly record struct ConditionContext(ConditionPlace Place)
    {
        public static ConditionContext Symbol => new ConditionContext(ConditionPlace.Symbol);

        public static ConditionContext Where => new ConditionContext(ConditionPlace.Where);

        public static ConditionContext Around => new ConditionContext(ConditionPlace.Around);
    }
}
