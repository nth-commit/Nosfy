using System.Collections.Generic;
using System.Linq;
using Nosfy.Compiler.Language;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// The parser generated from nosfy.ebnf (<see cref="NosfyGrammar"/>), on every
    /// .nosfy file in the repository. Its typed views are the syntax tree <see cref="Parser"/> returns.
    /// </summary>
    public class GeneratedParserTests
    {
        public static TheoryData<string> Files() => ParserConformanceTests.Files();

        /// <summary>The tree holds every token of the file, in order, and spans what it holds.</summary>
        [Theory]
        [MemberData(nameof(Files))]
        public void The_tree_holds_every_token(string path)
        {
            var text = Repository.Read(path);
            var tokens = Lexer.Lex(text, new List<NosfyDiagnostic>());
            var result = NosfyGrammar.Parse(tokens);

            Assert.Equal(tokens.Take(tokens.Length - 1), Leaves(result.Root).Select(l => l.Token));
            AssertSpans(result.Root);
        }

        [Fact]
        public void Typed_views_read_the_tree()
        {
            var result = NosfyGrammar.Parse(Lexer.Lex(Repository.Read("samples/Minimal/Rules/Minimal.nosfy"), new List<NosfyDiagnostic>()));
            var file = NosfyGrammar.FileSyntax.From(result.Root)!;

            Assert.Empty(result.Diagnostics);
            Assert.Equal("Contoso", string.Join(".", Assert.IsType<NosfyGrammar.NamespaceHeaderSyntax>(file.Header!.Choice?.Value).QualifiedName!.Identifiers.Select(i => i.Text)));

            var rules = file.FileBody!.Items.Select(i => i.Choice?.Value).OfType<NosfyGrammar.RuleSyntax>().ToList();
            Assert.Equal(new[] { "MIN001", "MIN002", "MIN003", "MIN004", "MIN005" }, rules.Select(r => r.Identifier!.Text));
            Assert.Equal(
                new NosfyGrammar.Severity?[] { NosfyGrammar.Severity.Warning, NosfyGrammar.Severity.Error, NosfyGrammar.Severity.Warning, NosfyGrammar.Severity.Warning, NosfyGrammar.Severity.Warning },
                rules.Select(r => r.Settings.Select(s => s.Choice?.Value).OfType<NosfyGrammar.SeveritySettingSyntax>().Single().Severity));
            Assert.Equal(NosfyGrammar.VerbKind.Forbid, Assert.IsType<NosfyGrammar.VerbSyntax>(rules[0].RuleBody!.Effect!.Choice?.Value).Kind);
            Assert.Equal(
                new[] { NosfyGrammar.ExampleKind.Example, NosfyGrammar.ExampleKind.Nonexample },
                rules[0].RuleBody!.Examples.Select(e => e.Kind!.Value));
        }

        /// <summary>
        /// A rule's line out of order is a Misplaced node the parser doesn't report
        /// (<c>ReportMisplaced</c>). The Binder reports it once, in its own words. A misplaced
        /// line anywhere else is the parser's to report.
        /// </summary>
        [Fact]
        public void Leaves_a_rules_lines_out_of_order_to_the_binder()
        {
            var inRule = "namespace Contoso.X\nrule X1 \"T\"\n    forbid System.Console\n    severity error\n";
            var result = NosfyGrammar.Parse(Lexer.Lex(inRule, new List<NosfyDiagnostic>()));

            Assert.Empty(result.Diagnostics);
            var misplaced = Assert.Single(Nodes(result.Root), n => n.Kind == NosfyGrammar.Kind.Misplaced);
            Assert.IsType<NosfyGrammar.SettingSyntax>(NosfyGrammar.MisplacedSyntax.From(misplaced)!.Line.Value);
            Assert.Equal(new[] { "Settings come before the effect" }, ParserTests.SyntaxErrors(inRule).Select(d => d.Message));

            var atTop = "namespace Contoso.X\nselector S\n    is System.Object\nseverity error\n";
            Assert.Single(NosfyGrammar.Parse(Lexer.Lex(atTop, new List<NosfyDiagnostic>())).Diagnostics);
        }

        /// <summary>
        /// A view's Lines hold its node's lines in order, with the Error and Misplaced nodes the
        /// parser put in place of a line. A line the parser stopped in partway is its own node.
        /// </summary>
        [Fact]
        public void Lines_hold_each_line_and_the_errors_in_their_place()
        {
            var text = "namespace Contoso.X\nrule X1 \"T\"\n    severity error\n    severity ,\n    )\n    forbid System.Console\n    category \"Style\"\n";
            var result = NosfyGrammar.Parse(Lexer.Lex(text, new List<NosfyDiagnostic>()));
            var file = NosfyGrammar.FileSyntax.From(result.Root)!;
            Assert.Equal(new[] { "HeaderSyntax", "FileBodySyntax" }, file.Lines.Select(l => l.Value!.GetType().Name));

            var item = Assert.IsType<NosfyGrammar.ItemSyntax>(Assert.Single(file.FileBody!.Lines).Value);
            var rule = Assert.IsType<NosfyGrammar.RuleSyntax>(item.Choice?.Value);
            Assert.Equal(new[] { "SettingSyntax", "SettingSyntax", "ErrorSyntax", "RuleBodySyntax" }, rule.Lines.Select(l => l.Value!.GetType().Name));

            // A line the parser stopped in keeps what it read, and ends with the Error node.
            var setting = Assert.IsType<NosfyGrammar.SettingSyntax>(rule.Lines[1].Value);
            Assert.Null(Assert.IsType<NosfyGrammar.SeveritySettingSyntax>(setting.Choice!.Value.Value).Severity);
            Assert.Equal(",", setting.Node.ErrorAtEnd()!.Words());
            Assert.Null(((NosfyGrammar.SettingSyntax)rule.Lines[0].Value!).Node.ErrorAtEnd());

            var body = Assert.IsType<NosfyGrammar.RuleBodySyntax>(rule.Lines[3].Value);
            Assert.Equal(new[] { "EffectSyntax", "MisplacedSyntax" }, body.Lines.Select(l => l.Value!.GetType().Name));
        }

        /// <summary>A switch over a setting's option needs an arm for each option, and one for null.</summary>
        [Fact]
        public void Unions_hold_each_option()
        {
            var result = NosfyGrammar.Parse(Lexer.Lex(Repository.Read("samples/Minimal/Rules/Minimal.nosfy"), new List<NosfyDiagnostic>()));
            var file = NosfyGrammar.FileSyntax.From(result.Root)!;

            var items = file.FileBody!.Items.Select(i => i.Choice switch
            {
                NosfyGrammar.SelectorSyntax s => "selector " + s.Identifier!.Text,
                NosfyGrammar.PreludeSyntax => "prelude",
                NosfyGrammar.TargetSyntax => "target",
                NosfyGrammar.PackageSyntax => "package",
                NosfyGrammar.AssemblySyntax => "assembly",
                NosfyGrammar.RuleSyntax r => "rule " + r.Identifier!.Text + ": " + string.Join(", ", r.Settings.Select(Show)),
                null => "none",
            });

            Assert.Equal(
                new[]
                {
                    "target",
                    "rule MIN001: severity Warning, message",
                    "rule MIN002: severity Error, message",
                    "selector EntryPoint",
                    "rule MIN003: severity Warning, message",
                    "rule MIN004: severity Warning, message",
                    "assembly",
                    "rule MIN005: severity Warning, message",
                },
                items);

            static string Show(NosfyGrammar.SettingSyntax setting) => setting.Choice switch
            {
                NosfyGrammar.SeveritySettingSyntax s => "severity " + s.Severity,
                NosfyGrammar.CategorySettingSyntax => "category",
                NosfyGrammar.MessageSettingSyntax => "message",
                NosfyGrammar.BecauseSettingSyntax => "because",
                NosfyGrammar.HelpSettingSyntax => "help",
                null => "none",
            };
        }

        /// <summary>
        /// Every typed property reads every node of every .nosfy file without throwing, and a node
        /// with a choice of options names its option unless the parser put an Error or Misplaced
        /// node in it.
        /// </summary>
        [Fact]
        public void Typed_properties_read_every_node()
        {
            var cases = new HashSet<string>();
            foreach (object[] row in (System.Collections.IEnumerable)Files())
            {
                var result = NosfyGrammar.Parse(Lexer.Lex(Repository.Read((string)row[0]), new List<NosfyDiagnostic>()));
                foreach (var node in Nodes(result.Root))
                {
                    var view = NosfyGrammar.Syntax.From(node).Value!;
                    Read(view);
                    if (view.GetType().GetProperty("Choice") is { } choice)
                    {
                        var option = choice.GetValue(view);
                        var broken = node.Children.Any(c => c is NosfyGrammar.Node { Kind: NosfyGrammar.Kind.Error or NosfyGrammar.Kind.Misplaced });
                        Assert.True(option != null || broken, $"{(string)row[0]}: {node} names no option");
                        if (option != null)
                        {
                            var value = option.GetType().GetProperty("Value")!.GetValue(option)!;
                            cases.Add(value.GetType().Name);
                            Read(value);
                        }
                    }
                }
            }

            Assert.Contains("ParenthesizedPrimarySyntax", cases);
            Assert.Contains("SubstituteFixActionSyntax", cases);
            Assert.Contains("SymbolKind", cases);

            static void Read(object view)
            {
                foreach (var property in view.GetType().GetProperties())
                {
                    property.GetValue(view);
                }
            }
        }

        /// <summary>Each shape of the typed tree, read from a file that uses it.</summary>
        [Fact]
        public void Typed_tree_reads_each_shape()
        {
            const string text =
                "namespace Contoso\n" +
                "\n" +
                "selector Constants\n" +
                "    field const case upper_snake\n" +
                "\n" +
                "rule TST001 \"Title\"\n" +
                "    severity info\n" +
                "    effect\n" +
                "        forbid System.*.Console.**\n" +
                "            parameters contains (int)\n" +
                "        in (class or local_function)\n" +
                "    fix \"Make it public\"\n" +
                "        add public on site type\n" +
                "        remove statement\n" +
                "        substitute \"x\"\n";
            var result = NosfyGrammar.Parse(Lexer.Lex(text, new List<NosfyDiagnostic>()));
            Assert.Empty(result.Diagnostics);
            var items = NosfyGrammar.FileSyntax.From(result.Root)!.FileBody!.Items.Select(i => i.Choice?.Value).ToList();
            var selector = Assert.IsType<NosfyGrammar.SelectorSyntax>(items[0]);
            var rule = Assert.IsType<NosfyGrammar.RuleSyntax>(items[1]);

            // Keyword enums, a Modifier flattened with Accessibility, and a case of NameTest.
            var constants = Primaries(Assert.IsType<NosfyGrammar.LineSyntax>(selector.SelectorBlock!.SelectorItems.Single().Choice?.Value));
            Assert.Equal(NosfyGrammar.SymbolKind.Field, constants[0]);
            Assert.Equal(NosfyGrammar.Modifier.Const, constants[1]);
            var nameTest = Assert.IsType<NosfyGrammar.NameTestSyntax>(constants[2]);
            Assert.Equal(NosfyGrammar.Case.UpperSnake, Assert.IsType<NosfyGrammar.CaseNameTestSyntax>(nameTest.Choice?.Value).Case);

            // A union case named by its keyword, and a Kind for keywords inside a production.
            Assert.Equal(NosfyGrammar.Severity.Info, Assert.IsType<NosfyGrammar.SeveritySettingSyntax>(rule.Settings.Single().Choice?.Value).Severity);
            var effect = Assert.IsType<NosfyGrammar.EffectEffectSyntax>(rule.RuleBody!.Effect!.Choice?.Value);
            var lines = effect.Node.First(NosfyGrammar.Kind.EffectBlock) is { } block
                ? new NosfyGrammar.EffectBlockSyntax(block).Lines.Select(l => Assert.IsType<NosfyGrammar.EffectLineSyntax>(l.Value).Choice?.Value).ToList()
                : throw new Xunit.Sdk.XunitException("No effect block");
            var verb = Assert.IsType<NosfyGrammar.VerbSyntax>(lines[0]);
            Assert.Equal(NosfyGrammar.VerbKind.Forbid, verb.Kind);

            // Options named by a comment: OneSegment, AnySegments, Parenthesized.
            var pattern = Assert.IsType<NosfyGrammar.PatternSyntax>(Primaries(verb.Conditions!.ConditionLine!.OrExpr!).Single());
            Assert.Equal(
                new[] { "NamePartSyntax", "OneSegmentPatternPartSyntax", "NamePartSyntax", "AnySegmentsPatternPartSyntax" },
                pattern.PatternParts.Select(p => p.Choice?.Value!.GetType().Name));
            var clause = Assert.IsType<NosfyGrammar.ClauseSyntax>(lines[1]);
            Assert.Equal(NosfyGrammar.ClauseKind.In, clause.Kind);
            var parenthesized = Assert.IsType<NosfyGrammar.ParenthesizedPrimarySyntax>(Assert.IsType<NosfyGrammar.PrimarySyntax>(Assert.Single(Factors(clause.Conditions!.ConditionLine!.OrExpr!)).Choice?.Value).Choice?.Value);
            Assert.Equal(new object?[] { NosfyGrammar.SymbolKind.Class, NosfyGrammar.SymbolKind.LocalFunction }, Primaries(parenthesized.Line!));

            // An optional keyword is a bool.
            var parameters = Assert.IsType<NosfyGrammar.ParametersPrimarySyntax>(Primaries(verb.Conditions.ConditionBlock!.ConditionLines.Single().OrExpr!).Single());
            Assert.True(parameters.Contains);
            Assert.Equal("int", parameters.ParameterList!.TypeRefs.Single().NameParts.Single().Identifier!.Text);

            // Options that share a keyword, named by the keyword and what follows it; a typed token as a case.
            var actions = rule.RuleBody.Fixes.Single().FixBody!.FixActions.Select(a => a.Choice?.Value).ToList();
            var add = Assert.IsType<NosfyGrammar.AddModifierFixActionSyntax>(actions[0]);
            Assert.Equal(NosfyGrammar.Modifier.Public, add.Modifier);
            Assert.Equal(NosfyGrammar.FixTargetKind.SiteType, add.FixTarget!.Kind);
            Assert.IsType<NosfyGrammar.RemoveStatementFixActionSyntax>(actions[1]);
            var substitute = Assert.IsType<NosfyGrammar.SubstituteFixActionSyntax>(actions[2]);
            Assert.Equal("x", Assert.IsType<NosfyGrammar.StringToken>(substitute.Template!.Choice?.Value).Text);
        }

        /// <summary>The factors of a condition line's first alternative.</summary>
        private static IReadOnlyList<NosfyGrammar.FactorSyntax> Factors(NosfyGrammar.OrExprSyntax or) => or.Terms[0].Factors;

        /// <summary>The options of the primaries of a line, one per factor, with each 'or' alternative after the one before.</summary>
        private static List<object?> Primaries(NosfyGrammar.LineSyntax line) => Primaries(line.OrExpr!);

        private static List<object?> Primaries(NosfyGrammar.OrExprSyntax or) =>
            or.Terms
                .SelectMany(t => t.Factors)
                .Select(f => Assert.IsType<NosfyGrammar.PrimarySyntax>(f.Choice?.Value).Choice?.Value)
                .ToList();

        /// <summary>
        /// Syntax.From gives every node of every .nosfy file in the repository the view of its
        /// kind. The broken feature cases supply Error and Misplaced nodes.
        /// </summary>
        [Fact]
        public void Every_node_has_a_view_of_its_kind()
        {
            var kinds = new HashSet<NosfyGrammar.Kind>();
            foreach (object[] row in (System.Collections.IEnumerable)Files())
            {
                var path = (string)row[0];
                var result = NosfyGrammar.Parse(Lexer.Lex(Repository.Read(path), new List<NosfyDiagnostic>()));
                foreach (var node in Nodes(result.Root))
                {
                    var view = NosfyGrammar.Syntax.From(node).Value!;

                    Assert.Equal(node.Kind + "Syntax", view.GetType().Name);
                    Assert.Same(node, view.GetType().GetProperty("Node")!.GetValue(view));
                    kinds.Add(node.Kind);
                }
            }

            Assert.Contains(NosfyGrammar.Kind.Error, kinds);
            Assert.Contains(NosfyGrammar.Kind.Misplaced, kinds);
        }

        /// <summary>A switch over Syntax reads a rule's ID without looking at node kinds.</summary>
        [Fact]
        public void Syntax_switches_on_any_node()
        {
            var result = NosfyGrammar.Parse(Lexer.Lex(Repository.Read("samples/Minimal/Rules/Minimal.nosfy"), new List<NosfyDiagnostic>()));

            var ids = Nodes(result.Root)
                .Select(n => NosfyGrammar.Syntax.From(n) switch
                {
                    NosfyGrammar.RuleSyntax rule => rule.Identifier!.Text,
                    _ => null,
                })
                .Where(id => id != null);

            Assert.Equal(new[] { "MIN001", "MIN002", "MIN003", "MIN004", "MIN005" }, ids);
        }

        private static IEnumerable<NosfyGrammar.Node> Nodes(NosfyGrammar.Node node) =>
            new[] { node }.Concat(node.Children.OfType<NosfyGrammar.Node>().SelectMany(Nodes));

        private static IEnumerable<NosfyGrammar.Leaf> Leaves(NosfyGrammar.Element element) => element switch
        {
            NosfyGrammar.Leaf leaf => new[] { leaf },
            NosfyGrammar.Node node => node.Children.SelectMany(Leaves),
            _ => Enumerable.Empty<NosfyGrammar.Leaf>(),
        };

        private static void AssertSpans(NosfyGrammar.Node node)
        {
            foreach (var child in node.Children)
            {
                if (child is NosfyGrammar.Node inner)
                {
                    Assert.True(node.Span.Start <= inner.Span.Start && inner.Span.End <= node.Span.End, $"{inner} is outside {node}");
                    AssertSpans(inner);
                }
            }
        }
    }
}
