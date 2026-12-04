using System.Collections.Generic;
using System.Linq;
using Rules.Compiler.Language;

namespace Rules.Compiler.Tests
{
    /// <summary>
    /// The parser generated from grammar/rules.ebnf (<see cref="RulesGrammar"/>), on every
    /// .rules file in the repository. <see cref="Parser"/> builds the syntax records from its tree.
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
            var tokens = Lexer.Lex(text, new List<RulesDiagnostic>());
            var result = RulesGrammar.Parse(tokens);

            Assert.Equal(tokens.Take(tokens.Length - 1), Leaves(result.Root).Select(l => l.Token));
            AssertSpans(result.Root);
        }

        [Fact]
        public void Typed_views_read_the_tree()
        {
            var result = RulesGrammar.Parse(Lexer.Lex(Repository.Read("samples/Minimal/Rules/Minimal.rules"), new List<RulesDiagnostic>()));
            var file = RulesGrammar.FileSyntax.From(result.Root)!.Value;

            Assert.Empty(result.Diagnostics);
            Assert.Equal("Contoso", string.Join(".", file.Header!.Value.QualifiedName!.Value.Identifiers.Select(i => i.Token.Text)));

            var rules = file.FileBody!.Value.Items.Select(i => i.Rule).Where(r => r != null).Select(r => r!.Value).ToList();
            Assert.Equal(new[] { "MIN001", "MIN002", "MIN003", "MIN004" }, rules.Select(r => r.Identifier!.Token.Text));
            Assert.Equal(new[] { "warning", "error", "warning", "warning" }, rules.Select(r => r.Settings.First().Severity!.Value.Node.Children.OfType<RulesGrammar.Leaf>().First().Token.Text));
            Assert.Equal("EntryPoint", file.FileBody!.Value.Items.Select(i => i.Selector).Single(s => s != null)!.Value.Identifier!.Token.Text);
        }

        /// <summary>With Unions on, a switch over an item's option needs an arm for each option, and one for null.</summary>
        [Fact]
        public void Unions_hold_each_option()
        {
            var result = RulesGrammar.Parse(Lexer.Lex(Repository.Read("samples/Minimal/Rules/Minimal.rules"), new List<RulesDiagnostic>()));
            var file = RulesGrammar.FileSyntax.From(result.Root)!.Value;

            var items = file.FileBody!.Value.Items.Select(i => i.Choice switch
            {
                RulesGrammar.SelectorSyntax s => "selector " + s.Identifier!.Token.Text,
                RulesGrammar.PreludeSyntax => "prelude",
                RulesGrammar.TargetSyntax => "target",
                RulesGrammar.RuleSyntax r => "rule " + r.Identifier!.Token.Text,
                null => "none",
            });

            Assert.Equal(new[] { "target", "rule MIN001", "rule MIN002", "selector EntryPoint", "rule MIN003", "rule MIN004" }, items);
        }

        /// <summary>
        /// Syntax.From gives every node of every .rules file in the repository the view of its
        /// kind. The broken feature cases supply Error and Misplaced nodes.
        /// </summary>
        [Fact]
        public void Every_node_has_a_view_of_its_kind()
        {
            var kinds = new HashSet<RulesGrammar.Kind>();
            foreach (object[] row in (System.Collections.IEnumerable)Files())
            {
                var path = (string)row[0];
                var result = RulesGrammar.Parse(Lexer.Lex(Repository.Read(path), new List<RulesDiagnostic>()));
                foreach (var node in Nodes(result.Root))
                {
                    var view = RulesGrammar.Syntax.From(node).Value!;

                    Assert.Equal(node.Kind + "Syntax", view.GetType().Name);
                    Assert.Same(node, view.GetType().GetProperty("Node")!.GetValue(view));
                    kinds.Add(node.Kind);
                }
            }

            Assert.Contains(RulesGrammar.Kind.Error, kinds);
            Assert.Contains(RulesGrammar.Kind.Misplaced, kinds);
        }

        /// <summary>A switch over Syntax reads a rule's ID without looking at node kinds.</summary>
        [Fact]
        public void Syntax_switches_on_any_node()
        {
            var result = RulesGrammar.Parse(Lexer.Lex(Repository.Read("samples/Minimal/Rules/Minimal.rules"), new List<RulesDiagnostic>()));

            var ids = Nodes(result.Root)
                .Select(n => RulesGrammar.Syntax.From(n) switch
                {
                    RulesGrammar.RuleSyntax rule => rule.Identifier!.Token.Text,
                    _ => null,
                })
                .Where(id => id != null);

            Assert.Equal(new[] { "MIN001", "MIN002", "MIN003", "MIN004" }, ids);
        }

        private static IEnumerable<RulesGrammar.Node> Nodes(RulesGrammar.Node node) =>
            new[] { node }.Concat(node.Children.OfType<RulesGrammar.Node>().SelectMany(Nodes));

        private static IEnumerable<RulesGrammar.Leaf> Leaves(RulesGrammar.Element element) => element switch
        {
            RulesGrammar.Leaf leaf => new[] { leaf },
            RulesGrammar.Node node => node.Children.SelectMany(Leaves),
            _ => Enumerable.Empty<RulesGrammar.Leaf>(),
        };

        private static void AssertSpans(RulesGrammar.Node node)
        {
            foreach (var child in node.Children)
            {
                if (child is RulesGrammar.Node inner)
                {
                    Assert.True(node.Span.Start <= inner.Span.Start && inner.Span.End <= node.Span.End, $"{inner} is outside {node}");
                    AssertSpans(inner);
                }
            }
        }
    }
}
