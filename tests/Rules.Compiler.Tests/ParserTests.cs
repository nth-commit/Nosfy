using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Rules.Compiler.Language;

namespace Rules.Compiler.Tests
{
    public class ParserTests
    {
        [Theory]
        [InlineData("samples/Architecture.rules")]
        [InlineData("samples/Style.rules")]
        [InlineData("samples/Minimal/Rules/Minimal.rules")]
        public void Parses_every_sample_without_diagnostics(string path)
        {
            var result = Parser.Parse(Repository.Read(path));

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            Assert.NotNull(result.RuleSet);
            Assert.NotEmpty(result.RuleSet!.Rules);
        }

        [Fact]
        public void Reads_rule_settings_effect_and_examples()
        {
            var ruleSet = Parser.Parse(Repository.Read("samples/Minimal/Rules/Minimal.rules")).RuleSet!;

            var rule = ruleSet.Rules.First();
            Assert.Equal("Contoso", ruleSet.Name?.ToString());
            Assert.Equal("MIN001", rule.Identifier!.Text);
            Assert.Equal("Read the time through TimeProvider", rule.String!.Text);
            Assert.Equal(new[] { "severity", "message" }, rule.Settings.Select(s => s.Node.Words().Split(' ')[0]));
            var body = rule.RuleBody!;
            Assert.Equal(RulesGrammar.EffectKind.Forbid, body.Effect!.Kind);
            Assert.StartsWith("either(", Show(body.Effect.Body!.ConditionLines));
            Assert.Equal(2, body.Examples.Count);
        }

        [Fact]
        public void Dedents_code_blocks_to_their_closing_fence()
        {
            var ruleSet = Parser.Parse(Repository.Read("samples/Minimal/Rules/Minimal.rules")).RuleSet!;

            var example = ruleSet.Rules.First().Bodies[0].Examples[0];
            Assert.Equal(RulesGrammar.ExampleKind.Example, example.Kind);
            Assert.StartsWith("public class Clock\n{\n    public", example.CodeBlock!.Text.Replace("\r\n", "\n"));
        }

        [Theory]
        [InlineData("forbid System.Console", "System.Console")]
        [InlineData("forbid System.Console or System.IO.File", "either(System.Console, System.IO.File)")]
        [InlineData("forbid method not static", "all(method, not(static))")]
        [InlineData("forbid not static method", "all(not(static), method)")]
        [InlineData("forbid Contoso.**.Infrastructure", "Contoso.**.Infrastructure")]
        [InlineData("forbid **.Main", "**.Main")]
        [InlineData("forbid property returns bool", "all(property, returns(bool))")]
        [InlineData("forbid local function", "local function")]
        [InlineData("forbid attribute System.Obsolete in class", "all(attribute System.Obsolete, in(class))")]
        [InlineData("forbid DataAccess\n        in Controller", "lines(DataAccess; in(Controller))")]
        [InlineData("forbid\n        System.Console\n        in method\n        public", "lines(System.Console; in(method); public)")]
        [InlineData("restrict type Infra to (Contoso.Composition or Infra)", "all(type, Infra, to(either(Contoso.Composition, Infra)))")]
        [InlineData("forbid X.Y\n        parameters contains (int, string)", "lines(X.Y; parameters contains)")]
        [InlineData("forbid prefix (\"I\" or \"T\") case pascal", "all(prefix, case)")]
        [InlineData("forbid assembly Contoso.*", "assembly Contoso.*")]
        public void Reads_conditions(string effect, string expected)
        {
            Assert.Equal(expected, Show(ParseEffect(effect)));
        }

        [Fact]
        public void Reads_either_and_neither_as_indented_lists()
        {
            const string effect =
                "require suffix \"Async\"\n" +
                "        method\n" +
                "        either\n" +
                "            public\n" +
                "            protected\n" +
                "        neither\n" +
                "            Contoso.Tests\n" +
                "            **.Main";

            Assert.Equal(
                "lines(suffix; method; either(public, protected); neither(Contoso.Tests, **.Main))",
                Show(ParseEffect(effect)));
        }

        [Fact]
        public void Reads_selectors_with_examples()
        {
            const string text =
                "selector Handler\n" +
                "    implements MediatR.IRequestHandler<,>\n" +
                "    not abstract\n" +
                "    example ```\n" +
                "        class [|H|] { }\n" +
                "        ```\n" +
                "    nonexample \"abstract\" ```\n" +
                "        abstract class H { }\n" +
                "        ```\n";

            var result = Parser.Parse(text);

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            var selector = Assert.Single(result.RuleSet!.Selectors);
            Assert.Equal("Handler", selector.Name.Text);
            Assert.Equal("lines(implements(MediatR.IRequestHandler<,>); not(abstract))", Show(selector.Lines));
            Assert.Equal(2, selector.Examples.Length);
        }

        [Theory]
        [InlineData("forbid either System.Console", "Expected the conditions of 'either'")]
        [InlineData("forbid List<int>", "'List' is not qualified")]
        [InlineData("forbid **", "needs a dotted name")]
        [InlineData("forbid", "Expected a condition, found the end of the line")]
        public void Reports_condition_errors(string effect, string message)
        {
            var result = Parser.Parse($"rule TEST1 \"Title\"\n    {effect}\n");

            Assert.Contains(message, Assert.Single(result.Diagnostics).Message);
        }

        [Fact]
        public void Reports_conditions_after_a_selectors_examples()
        {
            const string text =
                "selector Handler\n" +
                "    class\n" +
                "    example ```\n" +
                "        class [|H|] { }\n" +
                "        ```\n" +
                "    sealed\n";

            var diagnostic = Assert.Single(Parser.Parse(text).Diagnostics);

            Assert.Equal("A selector's conditions come before its examples", diagnostic.Message);
            Assert.Equal("sealed", text.Substring(diagnostic.Span.Start, diagnostic.Span.Length));
        }

        [Theory]
        [InlineData("rule BAD1 \"Title\"\n\tforbid System.Console\n", "tab")]
        [InlineData("rule BAD1 \"Title\"\n        forbid System.Console\n    severity error\n", "indent")]
        [InlineData("  rule BAD1 \"Title\"\n    forbid System.Console\n", "indent")]
        public void Reports_layout_errors(string text, string word)
        {
            var diagnostic = Assert.Single(Parser.Parse(text).Diagnostics);

            Assert.Contains(word, diagnostic.Message, System.StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Ignores_layout_inside_parentheses()
        {
            var effect = ParseEffect("forbid (System.Console\n            or System.IO.File)");

            Assert.Equal("either(System.Console, System.IO.File)", Show(effect));
        }

        [Fact]
        public void Reads_cases()
        {
            var rule = Parser.Parse(Repository.Read("samples/Architecture.rules")).RuleSet!.Rules.Single(r => r.Identifier!.Text == "ARCH005");

            var cases = rule.RuleCases;
            Assert.Equal(2, cases.Count);
            Assert.Null(cases[0].String);
            Assert.StartsWith("{target} is being replaced", cases[1].String!.Text);
            Assert.All(cases, c => Assert.Single(c.RuleBody!.Fixes));
            Assert.Equal(2, rule.Bodies.Count);
        }

        [Theory]
        [InlineData(
            "    case\n        forbid System.Console\n",
            "case", "A rule with cases needs two or more")]
        [InlineData(
            "    forbid System.Console\n    case\n        forbid System.IO.File\n",
            "case", "A rule has one effect or two or more cases, not both")]
        [InlineData(
            "    case\n        forbid System.Console\n    case\n        forbid System.IO.File\n    severity error\n",
            "severity", "Settings come before the cases")]
        [InlineData(
            "    case\n        forbid System.Console\n    case\n        forbid System.IO.File\n    nonexample ```\n        class C { }\n        ```\n",
            "nonexample", "In a rule with cases, effects, fixes and examples go inside a case")]
        [InlineData(
            "    case\n        severity error\n        forbid System.Console\n    case\n        forbid System.IO.File\n",
            "severity", "A case may set only 'message'")]
        [InlineData(
            "    case \"plain\"\n        forbid System.Console\n    case\n        forbid System.IO.File\n",
            "\"plain\"", "Expected the end of the line, found")]
        [InlineData(
            "    forbid System.Console\n    forbid System.IO.File\n",
            "forbid", "A rule has one effect; for several checks under one ID, use 'case' blocks")]
        public void Reports_misplaced_cases(string body, string at, string message)
        {
            var text = "rule CASE1 \"Title\"\n" + body;

            var diagnostic = Assert.Single(SyntaxErrors(text));

            Assert.StartsWith(message, diagnostic.Message);
            Assert.Equal(at, text.Substring(diagnostic.Span.Start, diagnostic.Span.Length));
        }

        [Fact]
        public void Reports_a_syntax_error_at_its_token()
        {
            const string text = "rule BAD1 \"Title\"\n    forbid System.Console ,\n";

            var diagnostic = Assert.Single(Parser.Parse(text).Diagnostics);

            Assert.Equal("RULES001", diagnostic.Descriptor.Id);
            Assert.Equal(",", text.Substring(diagnostic.Span.Start, diagnostic.Span.Length));
        }

        [Theory]
        [InlineData("add attribute \"System.Obsolete\"", "add attribute System.Obsolete Default")]
        [InlineData("add attribute \"System.Obsolete\" on symbol", "add attribute System.Obsolete Symbol")]
        [InlineData("remove attribute System.Obsolete on site type", "remove attribute System.Obsolete SiteType")]
        [InlineData("add sealed on site", "add sealed Site")]
        [InlineData("remove static", "remove static Default")]
        [InlineData("substitute \"{name}Async\"", "substitute {name}Async")]
        [InlineData("substitute \"global::System.Console.Out\"", "substitute global::System.Console.Out")]
        [InlineData("substitute ```\n            $receiver.Trim()\n            ```", "substitute $receiver.Trim()\n")]
        [InlineData("remove statement", "remove statement")]
        [InlineData("todo \"Check the caller\" on site", "todo Check the caller Site")]
        [InlineData("custom AddControllerBase", "custom AddControllerBase")]
        public void Reads_fix_actions(string action, string expected)
        {
            var result = Parser.Parse($"rule FIX1 \"Title\"\n    forbid System.Console\n    fix \"Title\"\n        {action}\n");

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            var fix = Assert.Single(result.RuleSet.Rules.Single().RuleBody!.Fixes);
            Assert.Equal(expected, ShowAction(Assert.Single(fix.FixBody!.FixActions)));
        }

        [Fact]
        public void Reads_fixes_with_examples_and_fixes_derived_from_the_effect()
        {
            var result = Parser.Parse(
                "rule FIX1 \"Title\"\n    require modifier sealed\n" +
                "    fix \"Seal it\"\n" +
                "        example \"open\" ```\n            class C { }\n            ```\n" +
                "        becomes ```\n            sealed class C { }\n            ```\n" +
                "    fix \"Other\"\n        remove statement\n" +
                "        example 1\n        becomes ```\n            sealed class C { }\n            ```\n");

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            var fixes = result.RuleSet.Rules.Single().RuleBody!.Fixes;
            Assert.Equal(new[] { "Seal it", "Other" }, fixes.Select(f => f.String!.Text));
            Assert.True(fixes[0].Derived);
            var example = Assert.Single(fixes[0].FixBody!.FixExamples);
            Assert.Equal("open", example.String!.Text);
            Assert.Equal("sealed class C { }\n", example.After!.Value.Text);
            Assert.Null(example.Integer);
            Assert.False(fixes[1].Derived);
            Assert.Single(fixes[1].FixBody!.FixActions);
            var reference = Assert.Single(fixes[1].FixBody!.FixExamples);
            Assert.Equal("1", reference.Integer!.Text);
            Assert.Null(reference.Before);
        }

        [Theory]
        [InlineData(
            "    fix \"Title\"\n        example ```\n            class C { }\n            ```\n",
            "", "Expected 'becomes' on the next line")]
        [InlineData(
            "    fix \"Title\"\n        example\n        becomes ```\n            class C { }\n            ```\n",
            "", "Expected a code block, or the number of one of the rule's examples")]
        [InlineData(
            "    fix \"Title\"\n        nonexample ```\n            class C { }\n            ```\n",
            "nonexample", "A fix's examples show what it writes, so a fix has no nonexamples")]
        [InlineData(
            "    fix \"Title\"\n        example ```\n            class C { }\n            ```\n        becomes ```\n            class C { }\n            ```\n        custom Seal\n",
            "custom", "A fix's actions come before its examples")]
        [InlineData(
            "    example ```\n        class C { }\n        ```\n    becomes ```\n        class C { }\n        ```\n",
            "becomes", "Only an example inside a 'fix' has a 'becomes' block")]
        [InlineData(
            "    fix \"Title\"\n    example ```\n        class C { }\n        ```\n",
            "example", "A rule's examples come before its fixes")]
        public void Reports_misplaced_fix_examples(string body, string at, string message)
        {
            var text = "rule FIX1 \"Title\"\n    forbid attribute System.Obsolete\n" + body;

            var diagnostic = Assert.Single(SyntaxErrors(text));

            Assert.StartsWith(message, diagnostic.Message);
            Assert.Equal(at, text.Substring(diagnostic.Span.Start, diagnostic.Span.Length));
        }

        [Theory]
        [InlineData("add attribute", "Expected a string or code block template, found the end of the line")]
        [InlineData("add", "Expected 'attribute' or a modifier, found the end of the line")]
        [InlineData("substitute 42", "Expected a string or code block template, found number 42")]
        [InlineData("remove", "Expected 'attribute', 'statement' or a modifier, found the end of the line")]
        [InlineData("add sealed on nowhere", "Expected 'symbol', 'site' or 'site type', found identifier 'nowhere'")]
        [InlineData("frob", "Expected a fix action ('add', 'remove', 'substitute', 'todo' or 'custom'), found identifier 'frob'")]
        public void Reports_fix_action_errors(string action, string message)
        {
            var result = Parser.Parse($"rule FIX1 \"Title\"\n    forbid System.Console\n    fix \"Title\"\n        {action}\n");

            Assert.Equal(new[] { message }, result.Diagnostics.Select(d => d.Message));
        }

        [Theory]
        [InlineData("forbid System.Collections.Generic.List<int>", "System.Collections.Generic.List<int>")]
        [InlineData("forbid System.Collections.Generic.Dictionary<string, System.Uri>", "System.Collections.Generic.Dictionary<string, System.Uri>")]
        [InlineData("forbid System.Collections.Generic.Dictionary<,>", "System.Collections.Generic.Dictionary<,>")]
        [InlineData("forbid implements System.Collections.Generic.IEnumerable<>", "implements(System.Collections.Generic.IEnumerable<>)")]
        public void Reads_generic_names(string effect, string expected) => Reads_conditions(effect, expected);

        [Fact]
        public void Rejects_braces()
        {
            const string text = "rule OLD1 \"Title\" {\n    forbid System.Console\n}\n";

            Assert.NotEmpty(Parser.Parse(text).Diagnostics);
        }

        /// <summary>The lines of an effect's conditions.</summary>
        private static ImmutableArray<ConditionLineSyntax> ParseEffect(string effect)
        {
            var result = Parser.Parse($"rule TEST1 \"Title\"\n    {effect}\n");

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            return result.RuleSet.Rules.Single().RuleBody!.Effect!.Body!.ConditionLines;
        }

        /// <summary>
        /// The syntax errors in a file: the parser's, and the Binder's for a rule's lines out of
        /// the grammar's order.
        /// </summary>
        internal static RulesDiagnostic[] SyntaxErrors(string text) =>
            RulesGenerator.Compile("Test.rules", text).Diagnostics.Where(d => d.Descriptor == RulesDiagnostics.SyntaxError).ToArray();

        private static string ShowAction(RulesGrammar.FixActionSyntax action) => action.Choice switch
        {
            RulesGrammar.AddAttributeFixActionSyntax a => $"add attribute {Text(a.Template!)} {Target(a.FixTarget)}",
            RulesGrammar.RemoveAttributeFixActionSyntax a => $"remove attribute {a.TypeRef!.Node.Words().Replace(" ", "")} {Target(a.FixTarget)}",
            RulesGrammar.AddModifierFixActionSyntax a => $"add {a.Modifier.ToString()!.ToLowerInvariant()} {Target(a.FixTarget)}",
            RulesGrammar.RemoveModifierFixActionSyntax a => $"remove {a.Modifier.ToString()!.ToLowerInvariant()} {Target(a.FixTarget)}",
            RulesGrammar.SubstituteFixActionSyntax a => $"substitute {Text(a.Template!)}",
            RulesGrammar.RemoveStatementFixActionSyntax => "remove statement",
            RulesGrammar.TodoFixActionSyntax a => $"todo {a.String!.Text} {Target(a.FixTarget)}",
            RulesGrammar.CustomFixActionSyntax a => $"custom {a.Identifier!.Text}",
            null => "(error)",
        };

        private static string Text(RulesGrammar.TemplateSyntax template) => template.Choice switch
        {
            RulesGrammar.StringToken s => s.Text,
            RulesGrammar.CodeBlockToken c => c.Text,
            null => "(error)",
        };

        /// <summary>A fix target, or Default without one.</summary>
        private static string Target(RulesGrammar.FixTargetSyntax? target) => target?.Kind?.ToString() ?? "Default";

        /// <summary>
        /// A compact rendering of conditions, for assertions: one line as itself, several as
        /// lines(a; b). A line that didn't parse is "error".
        /// </summary>
        internal static string Show(ImmutableArray<ConditionLineSyntax> lines) =>
            lines.Length == 1 ? Show(lines[0]) : $"lines({string.Join("; ", lines.Select(Show))})";

        private static string Show(ConditionLineSyntax line) => line switch
        {
            RulesGrammar.LineSyntax read => Show(read.OrExpr, read.Locate),
            ErrorConditionSyntax => "error",
        };

        /// <summary>A line, or what follows a locate keyword: juxtaposed conditions and the locate after them, joined by all.</summary>
        private static string Show(RulesGrammar.OrExprSyntax? or, RulesGrammar.LocateSyntax? locate)
        {
            var parts = new List<string>();
            if (or is { Terms.Count: 1 })
            {
                parts.AddRange(or.Terms[0].Factors.Select(Show));
            }
            else if (or != null)
            {
                parts.Add(Show(or));
            }

            if (locate != null)
            {
                parts.Add($"{((RulesGrammar.Leaf)locate.Node.Children[0]).Token.Text}({Show(locate.OrExpr, locate.Locate)})");
            }

            return parts.Count == 1 ? parts[0] : $"all({string.Join(", ", parts)})";
        }

        private static string Show(RulesGrammar.OrExprSyntax or) =>
            or.Terms.Count == 1 ? Show(or.Terms[0]) : $"either({string.Join(", ", or.Terms.Select(Show))})";

        private static string Show(RulesGrammar.TermSyntax term) =>
            term.Factors.Count == 1 ? Show(term.Factors[0]) : $"all({string.Join(", ", term.Factors.Select(Show))})";

        private static string Show(RulesGrammar.FactorSyntax factor) => factor.Choice switch
        {
            RulesGrammar.NotFactorSyntax not => $"not({Show(not.Factor!)})",
            RulesGrammar.PrimarySyntax primary => Show(primary),
            null => "error",
        };

        private static string Show(RulesGrammar.PrimarySyntax primary) => primary.Choice switch
        {
            RulesGrammar.ParenthesizedPrimarySyntax parenthesized => Show(parenthesized.Line!.OrExpr, parenthesized.Line.Locate),
            RulesGrammar.IdentifierToken name => name.Text,
            RulesGrammar.PatternSyntax pattern => pattern.ToString(),
            RulesGrammar.SymbolKind or RulesGrammar.Modifier => primary.Node.Words(),
            RulesGrammar.IsPrimarySyntax @is => $"is {@is.SymbolRef!.TypeRef}",
            RulesGrammar.DerivesPrimarySyntax derives => $"derives({Show(derives.Factor!)})",
            RulesGrammar.ImplementsPrimarySyntax implements => $"implements({Show(implements.Factor!)})",
            RulesGrammar.ReturnsPrimarySyntax returns => $"returns({Show(returns.Factor!)})",
            RulesGrammar.ParametersPrimarySyntax parameters => parameters.Contains ? "parameters contains" : "parameters",
            RulesGrammar.NestedPrimarySyntax => "nested",
            RulesGrammar.AnyPrimarySyntax => "any",
            RulesGrammar.AssemblyPrimarySyntax assembly => $"assembly {string.Join(".", assembly.AssemblyName!.PatternParts)}",
            RulesGrammar.AttributePrimarySyntax attribute => $"attribute {attribute.TypeRef}",
            RulesGrammar.ModifierPrimarySyntax modifier => modifier.Node.Words(),
            RulesGrammar.NameTestSyntax test => ((RulesGrammar.Leaf)test.Node.Children[0]).Token.Text,
            RulesGrammar.FilePrimarySyntax => "file",
            RulesGrammar.EitherPrimarySyntax either => $"either({Show(either.Block!)})",
            RulesGrammar.NeitherPrimarySyntax neither => $"neither({Show(neither.Block!)})",
            RulesGrammar.CustomPrimarySyntax custom => $"custom {custom.Identifier!.Text}",
            null => "error",
        };

        /// <summary>The lines of an `either` or `neither` block; a line that didn't parse is "error".</summary>
        private static string Show(RulesGrammar.BlockSyntax block) =>
            string.Join(", ", block.Node.Children.OfType<RulesGrammar.Node>().Select(child =>
                RulesGrammar.LineSyntax.From(child) is { } line && line.Node.First(RulesGrammar.Kind.Error) == null
                    ? Show(line.OrExpr, line.Locate)
                    : "error"));
    }
}
