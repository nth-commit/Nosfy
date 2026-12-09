using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Nosfy.Compiler.Language;

namespace Nosfy.Compiler.Tests
{
    public class ParserTests
    {
        [Theory]
        [InlineData("samples/Architecture.nosfy")]
        [InlineData("samples/Style.nosfy")]
        [InlineData("samples/EfCore.nosfy")]
        [InlineData("samples/Minimal/Rules/Minimal.nosfy")]
        public void Parses_every_sample_without_diagnostics(string path)
        {
            var result = Parser.Parse(Repository.Read(path));

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            Assert.NotNull(result.File);
            Assert.NotEmpty(result.File!.Rules);
        }

        [Fact]
        public void Reads_rule_settings_effect_and_examples()
        {
            var ruleSet = Parser.Parse(Repository.Read("samples/Minimal/Rules/Minimal.nosfy")).File!;

            var rule = ruleSet.Rules.First();
            Assert.Equal("Contoso", TreeReading.ReadHeader(ruleSet).Namespace);
            Assert.Equal("MIN001", rule.Identifier!.Text);
            Assert.Equal("Read the time through TimeProvider", rule.String!.Text);
            Assert.Equal(new[] { "severity", "message" }, rule.Settings.Select(s => s.Node.Words().Split(' ')[0]));
            var body = rule.RuleBody!;
            Assert.Equal(NosfyGrammar.VerbKind.Forbid, Assert.IsType<NosfyGrammar.VerbSyntax>(body.Effect!.Choice?.Value).Kind);
            Assert.StartsWith("either(", Show(body.Effect));
            Assert.Equal(2, body.Examples.Count);
        }

        [Fact]
        public void Dedents_code_blocks_to_their_closing_fence()
        {
            var ruleSet = Parser.Parse(Repository.Read("samples/Minimal/Rules/Minimal.nosfy")).File!;

            var example = ruleSet.Rules.First().Bodies[0].Examples[0];
            Assert.Equal(NosfyGrammar.ExampleKind.Example, example.Kind);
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
        [InlineData("forbid local_function", "local_function")]
        [InlineData("effect\n        forbid attribute System.Obsolete\n        in class", "lines(attribute System.Obsolete; in(class))")]
        [InlineData("effect\n        forbid attribute System.Obsolete\n        in Contoso.**\n        when method", "lines(attribute System.Obsolete; in(Contoso.**); when(method))")]
        [InlineData("effect\n        forbid attribute System.Obsolete\n        when\n            method\n            public", "lines(attribute System.Obsolete; when(lines(method; public)))")]
        [InlineData("effect\n        forbid DataAccess\n        in Controller", "lines(DataAccess; in(Controller))")]
        [InlineData("effect\n        forbid\n            System.Console\n            not static\n        in method", "lines(lines(System.Console; not(static)); in(method))")]
        [InlineData("effect\n        restrict type Infra\n        to (Contoso.Composition or Infra)", "lines(all(type, Infra); to(either(Contoso.Composition, Infra)))")]
        [InlineData("forbid (System.Console in method)", "all(System.Console, in(method))")]
        [InlineData("forbid X.Y\n        parameters contains (int, string)", "lines(X.Y; parameters contains)")]
        [InlineData("forbid prefix (\"I\" or \"T\") case pascal", "all(prefix, case)")]
        [InlineData("forbid assembly Contoso.*", "assembly Contoso.*")]
        [InlineData("forbid System.Linq.IQueryable<> as System.Collections.IEnumerable", "as(System.Linq.IQueryable<>, System.Collections.IEnumerable)")]
        [InlineData("effect\n        forbid class Query as not object\n        in method", "lines(as(all(class, Query), not(object)); in(method))")]
        [InlineData("forbid System.Linq.Queryable.Count\n        not expression", "lines(System.Linq.Queryable.Count; not(expression))")]
        [InlineData("forbid System.Linq.IQueryable as System.Collections.IEnumerable\n        not via System.Linq.Queryable.*", "lines(as(System.Linq.IQueryable, System.Collections.IEnumerable); not(via(System.Linq.Queryable.*)))")]
        public void Reads_conditions(string effect, string expected)
        {
            Assert.Equal(expected, Show(ParseEffect(effect)));
        }

        [Fact]
        public void Reads_either_and_neither_as_indented_lists()
        {
            const string effect =
                "effect\n" +
                "        require suffix \"Async\"\n" +
                "        when\n" +
                "            method\n" +
                "            either\n" +
                "                public\n" +
                "                protected\n" +
                "            neither\n" +
                "                Contoso.Tests\n" +
                "                **.Main";

            Assert.Equal(
                "lines(suffix; when(lines(method; either(public, protected); neither(Contoso.Tests, **.Main))))",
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
            var selector = Assert.Single(result.File!.Selectors);
            Assert.Equal("Handler", selector.Identifier!.Text);
            Assert.Equal("lines(implements(MediatR.IRequestHandler<,>); not(abstract))", Show(selector.ConditionLines));
            Assert.Equal(2, selector.Examples.Count);
        }

        [Theory]
        [InlineData("forbid either System.Console", "Expected the conditions of 'either'")]
        [InlineData("forbid List<int>", "'List' is not qualified")]
        [InlineData("forbid **", "needs a dotted name")]
        [InlineData("forbid System.Console or", "Expected a condition, found the end of the line")]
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

            var diagnostic = Assert.Single(SyntaxErrors(text));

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
            var rule = Parser.Parse(Repository.Read("samples/Architecture.nosfy")).File!.Rules.Single(r => r.Identifier!.Text == "ARCH005");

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

            Assert.Equal("NOSFY001", diagnostic.Descriptor.Id);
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
            var fix = Assert.Single(result.File.Rules.Single().RuleBody!.Fixes);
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
            var fixes = result.File.Rules.Single().RuleBody!.Fixes;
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
        private static NosfyGrammar.EffectSyntax ParseEffect(string effect)
        {
            var result = Parser.Parse($"rule TEST1 \"Title\"\n    {effect}\n");

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            return result.File.Rules.Single().RuleBody!.Effect!;
        }

        /// <summary>
        /// The syntax errors in a file: the parser's, and the Binder's for a rule's lines out of
        /// the grammar's order.
        /// </summary>
        internal static NosfyDiagnostic[] SyntaxErrors(string text) =>
            NosfyGenerator.Compile("Test.nosfy", text).Diagnostics.Where(d => d.Descriptor == NosfyDiagnostics.SyntaxError).ToArray();

        private static string ShowAction(NosfyGrammar.FixActionSyntax action) => action.Choice switch
        {
            NosfyGrammar.AddAttributeFixActionSyntax a => $"add attribute {Text(a.Template!)} {Target(a.FixTarget)}",
            NosfyGrammar.RemoveAttributeFixActionSyntax a => $"remove attribute {a.TypeRef!.Node.Words().Replace(" ", "")} {Target(a.FixTarget)}",
            NosfyGrammar.AddModifierFixActionSyntax a => $"add {a.Modifier.ToString()!.ToLowerInvariant()} {Target(a.FixTarget)}",
            NosfyGrammar.RemoveModifierFixActionSyntax a => $"remove {a.Modifier.ToString()!.ToLowerInvariant()} {Target(a.FixTarget)}",
            NosfyGrammar.SubstituteFixActionSyntax a => $"substitute {Text(a.Template!)}",
            NosfyGrammar.RemoveStatementFixActionSyntax => "remove statement",
            NosfyGrammar.TodoFixActionSyntax a => $"todo {a.String!.Text} {Target(a.FixTarget)}",
            NosfyGrammar.CustomFixActionSyntax a => $"custom {a.Identifier!.Text}",
            null => "(error)",
        };

        private static string Text(NosfyGrammar.TemplateSyntax template) => template.Choice switch
        {
            NosfyGrammar.StringToken s => s.Text,
            NosfyGrammar.CodeBlockToken c => c.Text,
            null => "(error)",
        };

        /// <summary>A fix target, or Default without one.</summary>
        private static string Target(NosfyGrammar.FixTargetSyntax? target) => target?.Kind?.ToString() ?? "Default";

        /// <summary>
        /// A compact rendering of conditions, for assertions: one line as itself, several as
        /// lines(a; b). A line that didn't parse is "error".
        /// </summary>
        internal static string Show(IReadOnlyList<NosfyGrammar.BlockLine> lines) =>
            lines.Count == 1 ? Show(lines[0]) : $"lines({string.Join("; ", lines.Select(Show))})";

        private static string Show(NosfyGrammar.BlockLine line) => line switch
        {
            NosfyGrammar.LineSyntax read => Show(read),
            NosfyGrammar.ErrorSyntax or NosfyGrammar.MisplacedSyntax => "error",
        };

        /// <summary>
        /// An effect, as <see cref="Show(IReadOnlyList{NosfyGrammar.BlockLine})"/> shows a
        /// selector's lines: the verb's conditions, then each clause as its keyword around its
        /// conditions, as in when(method).
        /// </summary>
        internal static string Show(NosfyGrammar.EffectSyntax effect) =>
            effect.Lines.Count == 1 ? Show(effect.Lines[0]) : $"lines({string.Join("; ", effect.Lines.Select(Show))})";

        private static string Show(NosfyGrammar.EffectPart part) => part.Value switch
        {
            NosfyGrammar.VerbSyntax verb => Show(verb.Conditions),
            NosfyGrammar.ClauseSyntax clause => $"{((NosfyGrammar.Leaf)clause.Node.Children[0]).Token.Text}({Show(clause.Conditions)})",
            _ => "error",
        };

        private static string Show(NosfyGrammar.ConditionsSyntax? conditions)
        {
            var lines = conditions?.Lines ?? System.Array.Empty<NosfyGrammar.ConditionBlockLine>();
            return lines.Count == 1 ? Show(lines[0]) : $"lines({string.Join("; ", lines.Select(Show))})";
        }

        private static string Show(NosfyGrammar.ConditionBlockLine line) => line.Value switch
        {
            NosfyGrammar.ConditionLineSyntax read when read.Conversion is { } conversion =>
                $"as({(read.OrExpr is { } or ? Show(or) : "error")}, {(conversion.Factor is { } factor ? Show(factor) : "error")})",
            NosfyGrammar.ConditionLineSyntax read => Show(read.OrExpr, null),
            _ => "error",
        };

        /// <summary>A line: `X as Y` as as(X, Y), with its locate after it.</summary>
        private static string Show(NosfyGrammar.LineSyntax line)
        {
            if (line.Conversion is not { } conversion)
            {
                return Show(line.OrExpr, line.Locate);
            }

            var shown = $"as({(line.OrExpr is { } or ? Show(or) : "error")}, {(conversion.Factor is { } factor ? Show(factor) : "error")})";
            return line.Locate is { } locate ? $"all({shown}, {Show(null, locate)})" : shown;
        }

        /// <summary>A line, or what follows a locate keyword: juxtaposed conditions and the locate after them, joined by all.</summary>
        private static string Show(NosfyGrammar.OrExprSyntax? or, NosfyGrammar.LocateSyntax? locate)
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
                parts.Add($"{((NosfyGrammar.Leaf)locate.Node.Children[0]).Token.Text}({Show(locate.OrExpr, null)})");
            }

            return parts.Count == 1 ? parts[0] : $"all({string.Join(", ", parts)})";
        }

        private static string Show(NosfyGrammar.OrExprSyntax or) =>
            or.Terms.Count == 1 ? Show(or.Terms[0]) : $"either({string.Join(", ", or.Terms.Select(Show))})";

        private static string Show(NosfyGrammar.TermSyntax term) =>
            term.Factors.Count == 1 ? Show(term.Factors[0]) : $"all({string.Join(", ", term.Factors.Select(Show))})";

        private static string Show(NosfyGrammar.FactorSyntax factor) => factor.Choice switch
        {
            NosfyGrammar.NotFactorSyntax not => $"not({Show(not.Factor!)})",
            NosfyGrammar.PrimarySyntax primary => Show(primary),
            null => "error",
        };

        private static string Show(NosfyGrammar.PrimarySyntax primary) => primary.Choice switch
        {
            NosfyGrammar.ParenthesizedPrimarySyntax parenthesized => Show(parenthesized.Line!),
            NosfyGrammar.IdentifierToken name => name.Text,
            NosfyGrammar.PatternSyntax pattern => pattern.ToString(),
            NosfyGrammar.SymbolKind or NosfyGrammar.Modifier => primary.Node.Words(),
            NosfyGrammar.IsPrimarySyntax @is => $"is {@is.SymbolRef!.TypeRef}",
            NosfyGrammar.DerivesPrimarySyntax derives => $"derives({Show(derives.Factor!)})",
            NosfyGrammar.ImplementsPrimarySyntax implements => $"implements({Show(implements.Factor!)})",
            NosfyGrammar.ReturnsPrimarySyntax returns => $"returns({Show(returns.Factor!)})",
            NosfyGrammar.ParametersPrimarySyntax parameters => parameters.Contains ? "parameters contains" : "parameters",
            NosfyGrammar.NestedPrimarySyntax => "nested",
            NosfyGrammar.AnyPrimarySyntax => "any",
            NosfyGrammar.AssemblyPrimarySyntax assembly => $"assembly {string.Join(".", assembly.AssemblyName!.PatternParts)}",
            NosfyGrammar.AttributePrimarySyntax attribute => $"attribute {attribute.TypeRef}",
            NosfyGrammar.ModifierPrimarySyntax modifier => modifier.Node.Words(),
            NosfyGrammar.NameTestSyntax test => ((NosfyGrammar.Leaf)test.Node.Children[0]).Token.Text,
            NosfyGrammar.FilePrimarySyntax => "file",
            NosfyGrammar.EitherPrimarySyntax either => $"either({Show(either.Block!)})",
            NosfyGrammar.NeitherPrimarySyntax neither => $"neither({Show(neither.Block!)})",
            NosfyGrammar.CustomPrimarySyntax custom => $"custom {custom.Identifier!.Text}",
            NosfyGrammar.ExpressionPrimarySyntax => "expression",
            NosfyGrammar.ViaPrimarySyntax via => $"via({Show(via.Factor!)})",
            null => "error",
        };

        /// <summary>The lines of an `either` or `neither` block; a line that didn't parse is "error".</summary>
        private static string Show(NosfyGrammar.BlockSyntax block) =>
            string.Join(", ", block.Lines.Select(line =>
                line.Value is NosfyGrammar.LineSyntax read && read.Node.ErrorAtEnd() == null
                    ? Show(read)
                    : "error"));
    }
}
