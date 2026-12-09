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
            Assert.Equal(NosfyGrammar.EffectKind.Forbid, body.Effect!.Kind);
            Assert.StartsWith("reference(or(", Show(body.Effect));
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
        [InlineData("forbid reference System.Console", "reference(System.Console)")]
        [InlineData("forbid reference System.Console or System.IO.File", "reference(or(System.Console, System.IO.File))")]
        [InlineData("forbid reference any", "reference(any)")]
        [InlineData("forbid reference Contoso.**.Infrastructure", "reference(Contoso.**.Infrastructure)")]
        [InlineData("forbid reference **.Main", "reference(**.Main)")]
        [InlineData("forbid reference System.Console.WriteLine(string)", "reference(System.Console.WriteLine(string))")]
        [InlineData("forbid reference System.String.Join(.., char, ..)", "reference(System.String.Join(.., char, ..))")]
        [InlineData("forbid reference System.Console\n        inside method\n            not modifier=static", "reference(System.Console); inside(method [not(modifier=static)])")]
        [InlineData("forbid reference System.Console\n        outside Contoso.Cli or Contoso.Tools", "reference(System.Console); outside(or(Contoso.Cli, Contoso.Tools))")]
        [InlineData("forbid reference System.Console\n        not System.Console.Error\n        inside method", "reference(System.Console); not(System.Console.Error); inside(method)")]
        [InlineData("forbid [System.Obsolete]\n        on method\n        inside Contoso.**", "[System.Obsolete]; on(method); inside(Contoso.**)")]
        [InlineData("forbid [System.Obsolete]\n        on\n            method\n            access=public", "[System.Obsolete]; on(error)")]
        [InlineData("require modifier=sealed\n        on class access=public modifier=static", "modifier=sealed; on(class access=public modifier=static)")]
        [InlineData("require prefix=\"I\"|\"T\" capitalization=pascal_case\n        on interface", "name(prefix=I|T capitalization=pascal_case); on(interface)")]
        [InlineData("require file=\"{name}.cs\"\n        on type", "file={name}.cs; on(type)")]
        [InlineData("require base Contoso.IHandler<$T> or Contoso.IHandler<$T, _>\n        on class\n            base Contoso.IValidator<$T>", "base(Contoso.IHandler<$T>, Contoso.IHandler<$T, _>); on(class [base(Contoso.IValidator<$T>)])")]
        [InlineData("forbid conversion any System.Linq.IQueryable to any System.Collections.IEnumerable\n        outside expression\n        not via System.Linq.Queryable.*", "conversion(any(System.Linq.IQueryable), any(System.Collections.IEnumerable)); outside(expression); not via(System.Linq.Queryable.*)")]
        [InlineData("forbid reference System.Threading.Tasks.Task.Wait\n        where custom InAsyncCode", "reference(System.Threading.Tasks.Task.Wait); where(custom InAsyncCode)")]
        [InlineData("forbid reference property\n        returns any System.Threading.Tasks.Task", "reference(property); returns(any(System.Threading.Tasks.Task))")]
        [InlineData("forbid reference declared in Contoso.Legacy", "reference(declared in(Contoso.Legacy))")]
        [InlineData("forbid reference [Xunit.Fact] method", "reference([Xunit.Fact] method)")]
        [InlineData("forbid reference field access=private_protected", "reference(field access=private_protected)")]
        [InlineData("forbid reference local_function", "reference(local_function)")]
        [InlineData("forbid reference type not nested", "reference(type not(nested))")]
        [InlineData("forbid reference not method modifier=static", "reference(not(method) modifier=static)")]
        [InlineData("forbid reference [Xunit.Fact] method access=public not modifier=async", "reference([Xunit.Fact] method access=public not(modifier=async))")]
        [InlineData("forbid reference class not (prefix=\"I\" capitalization=pascal_case) file=\"*.g.cs\"", "reference(class not(name(prefix=I capitalization=pascal_case)) file=*.g.cs)")]
        public void Reads_effects(string effect, string expected)
        {
            Assert.Equal(expected, Show(ParseEffect(effect, allowErrors: expected.Contains("error"))));
        }

        [Fact]
        public void Reads_either_and_except_as_indented_lists()
        {
            const string effect =
                "require suffix=\"Async\"\n" +
                "        on method\n" +
                "            either\n" +
                "                access=public\n" +
                "                access=protected\n" +
                "            except\n" +
                "                Contoso.Tests\n" +
                "                **.Main";

            Assert.Equal(
                "name(suffix=Async); on(method [either [access=public; access=protected]; except [Contoso.Tests; **.Main]])",
                Show(ParseEffect(effect)));
        }

        [Fact]
        public void Reads_selectors_with_examples()
        {
            const string text =
                "selector Handler\n" +
                "    base MediatR.IRequestHandler<_, _>\n" +
                "    not modifier=abstract\n" +
                "    example ```\n" +
                "        class [|H|] { }\n" +
                "        ```\n" +
                "    nonexample \"abstract\" ```\n" +
                "        abstract class H { }\n" +
                "        ```\n" +
                "\n" +
                "selector Entry = class modifier=static\n" +
                "    example ```\n" +
                "        static class [|Program|] { }\n" +
                "        ```\n";

            var result = Parser.Parse(text);

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            var selectors = result.File!.Selectors;
            Assert.Equal("Handler", selectors[0].Identifier!.Text);
            Assert.Equal("base(MediatR.IRequestHandler<_, _>); not(modifier=abstract)", Show(selectors[0].TestLines));
            Assert.Equal(2, selectors[0].Examples.Count);
            Assert.True(selectors[1].OneLine);
            Assert.Equal("class modifier=static", Show(selectors[1].Tests!));
            Assert.Single(selectors[1].Examples);
        }

        [Theory]
        [InlineData("forbid reference either System.Console", "'either' takes the lines indented under it")]
        [InlineData("forbid reference List<int>", "'List' is not qualified")]
        [InlineData("forbid reference **", "needs a dotted name")]
        [InlineData("forbid reference System.Console or", "Expected a test, such as a name, a kind or 'modifier=static', found the end of the line")]
        [InlineData("forbid System.Console", "write 'reference' before it, as in 'forbid reference System.Console'")]
        [InlineData("forbid reference type System.IO.File", "only kinds, attributes and 'key=' tests share a line")]
        [InlineData("forbid\n        reference System.Console", "A 'forbid' needs what it forbids on its line")]
        [InlineData("forbid reference System.Console\n        method or property not modifier=static", "'or' joins single tests")]
        [InlineData("forbid reference type\n        prefix=\"I\" not capitalization=pascal_case", "'not' takes all of a name's facets")]
        [InlineData("forbid [System.Obsolete]\n        method", "has nothing to narrow")]
        [InlineData("forbid reference System.Console\n        inside not method", "write 'outside method'")]
        public void Reports_test_errors(string effect, string message)
        {
            var diagnostics = NosfyGenerator.Compile("Test.nosfy", $"namespace Contoso\n\nrule TEST1 \"Title\"\n    {effect}\n").Diagnostics.Where(d => d.IsError);

            Assert.Contains(message, Assert.Single(diagnostics).Message);
        }

        [Fact]
        public void Reports_tests_after_a_selectors_examples()
        {
            const string text =
                "selector Handler\n" +
                "    class\n" +
                "    example ```\n" +
                "        class [|H|] { }\n" +
                "        ```\n" +
                "    modifier=sealed\n";

            var diagnostic = Assert.Single(SyntaxErrors(text));

            Assert.Equal("A selector's tests come before its examples", diagnostic.Message);
            Assert.Equal("modifier", text.Substring(diagnostic.Span.Start, diagnostic.Span.Length));
        }

        [Theory]
        [InlineData("rule BAD1 \"Title\"\n\tforbid reference System.Console\n", "tab")]
        [InlineData("rule BAD1 \"Title\"\n        forbid reference System.Console\n    severity error\n", "indent")]
        [InlineData("  rule BAD1 \"Title\"\n    forbid reference System.Console\n", "indent")]
        public void Reports_layout_errors(string text, string word)
        {
            var diagnostic = Assert.Single(Parser.Parse(text).Diagnostics);

            Assert.Contains(word, diagnostic.Message, System.StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Reads_cases()
        {
            var rule = Parser.Parse(Repository.Read("samples/Architecture.nosfy")).File!.Rules.Single(r => r.Identifier!.Text == "ARCH005");

            var cases = rule.RuleCases;
            Assert.Equal(2, cases.Count);
            Assert.Null(cases[0].String);
            Assert.StartsWith("{symbol} is being replaced", cases[1].String!.Text);
            Assert.All(cases, c => Assert.Single(c.RuleBody!.Fixes));
            Assert.Equal(2, rule.Bodies.Count);
        }

        [Theory]
        [InlineData(
            "    case\n        forbid reference System.Console\n",
            "case", "A rule with cases needs two or more")]
        [InlineData(
            "    forbid reference System.Console\n    case\n        forbid reference System.IO.File\n",
            "case", "A rule has one effect or two or more cases, not both")]
        [InlineData(
            "    case\n        forbid reference System.Console\n    case\n        forbid reference System.IO.File\n    severity error\n",
            "severity", "Settings come before the cases")]
        [InlineData(
            "    case\n        forbid reference System.Console\n    case\n        forbid reference System.IO.File\n    nonexample ```\n        class C { }\n        ```\n",
            "nonexample", "In a rule with cases, effects, fixes and examples go inside a case")]
        [InlineData(
            "    case\n        severity error\n        forbid reference System.Console\n    case\n        forbid reference System.IO.File\n",
            "severity", "A case may set only 'message'")]
        [InlineData(
            "    case \"plain\"\n        forbid reference System.Console\n    case\n        forbid reference System.IO.File\n",
            "\"plain\"", "Expected the end of the line, found")]
        [InlineData(
            "    forbid reference System.Console\n    forbid reference System.IO.File\n",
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
            const string text = "rule BAD1 \"Title\"\n    forbid reference System.Console ,\n";

            var diagnostic = Assert.Single(Parser.Parse(text).Diagnostics);

            Assert.Equal("NOSFY001", diagnostic.Descriptor.Id);
            Assert.Equal(",", text.Substring(diagnostic.Span.Start, diagnostic.Span.Length));
        }

        [Theory]
        [InlineData("add [System.Obsolete]", "add [System.Obsolete] Default")]
        [InlineData("add [System.Obsolete(\"Use B\")] to type", "add [System.Obsolete(\"Use B\")] to type")]
        [InlineData("remove [System.Obsolete] from type", "remove [System.Obsolete] from type")]
        [InlineData("add sealed to member", "add sealed to member")]
        [InlineData("remove static", "remove static Default")]
        [InlineData("substitute \"{name}Async\"", "substitute {name}Async")]
        [InlineData("substitute `global::System.Console.Out`", "substitute global::System.Console.Out")]
        [InlineData("substitute ```\n            global::System.Console.Out.Flush()\n            ```", "substitute global::System.Console.Out.Flush()\n")]
        [InlineData("custom AddControllerBase", "custom AddControllerBase")]
        public void Reads_fix_actions(string action, string expected)
        {
            var result = Parser.Parse($"rule FIX1 \"Title\"\n    forbid reference System.Console\n    fix \"Title\"\n        {action}\n");

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            var fix = Assert.Single(result.File.Rules.Single().RuleBody!.Fixes);
            Assert.Equal(expected, ShowAction(Assert.Single(fix.FixBody!.FixActions)));
        }

        [Fact]
        public void Reads_fixes_with_examples_and_fixes_derived_from_the_effect()
        {
            var result = Parser.Parse(
                "rule FIX1 \"Title\"\n    require modifier=sealed\n        on class\n" +
                "    example \"open\" ```\n        class [|C|] { }\n        ```\n" +
                "    fix \"Seal it\"\n" +
                "        example \"open\" file=\"C.cs\" ```\n            class C { }\n            ```\n" +
                "        becomes ```\n            sealed class C { }\n            ```\n" +
                "    fix \"Other\"\n        add sealed\n" +
                "        example 1\n        becomes ```\n            sealed class C { }\n            ```\n");

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            var fixes = result.File.Rules.Single().RuleBody!.Fixes;
            Assert.Equal(new[] { "Seal it", "Other" }, fixes.Select(f => f.String!.Text));
            Assert.True(fixes[0].Derived);
            var example = Assert.Single(fixes[0].FixBody!.FixExamples);
            Assert.Equal("open", example.String!.Text);
            Assert.Equal("C.cs", example.Path!.Value.Text);
            Assert.Equal("sealed class C { }\n", example.After!.Value.Text);
            Assert.NotNull(example.Before);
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
            var text = "rule FIX1 \"Title\"\n    forbid [System.Obsolete]\n" + body;

            var diagnostic = Assert.Single(SyntaxErrors(text));

            Assert.StartsWith(message, diagnostic.Message);
            Assert.Equal(at, text.Substring(diagnostic.Span.Start, diagnostic.Span.Length));
        }

        [Theory]
        [InlineData("add", "Expected an attribute in brackets, as in 'add [System.Obsolete]', or a modifier, found the end of the line")]
        [InlineData("substitute 42", "Expected a new name in quotes, C# between backticks, or a code block, found number 42")]
        [InlineData("remove", "Expected an attribute in brackets, as in 'remove [System.Obsolete]', or a modifier, found the end of the line")]
        [InlineData("add sealed to nowhere", "Expected 'member' or 'type', found identifier 'nowhere'")]
        [InlineData("frob", "Expected a fix action ('substitute', 'add', 'remove' or 'custom'), found identifier 'frob'")]
        public void Reports_fix_action_errors(string action, string message)
        {
            var result = Parser.Parse($"rule FIX1 \"Title\"\n    forbid reference System.Console\n    fix \"Title\"\n        {action}\n");

            Assert.Equal(new[] { message }, result.Diagnostics.Select(d => d.Message));
        }

        [Theory]
        [InlineData("forbid reference System.Collections.Generic.List<int>", "reference(System.Collections.Generic.List<int>)")]
        [InlineData("forbid reference System.Collections.Generic.Dictionary<string, System.Uri>", "reference(System.Collections.Generic.Dictionary<string, System.Uri>)")]
        [InlineData("forbid reference System.Collections.Generic.Dictionary<_, _>", "reference(System.Collections.Generic.Dictionary<_, _>)")]
        [InlineData("forbid reference System.Collections.Generic.List<any System.IO.Stream>", "reference(System.Collections.Generic.List<any System.IO.Stream>)")]
        [InlineData("forbid reference base System.Collections.Generic.IEnumerable<_>", "reference(base(System.Collections.Generic.IEnumerable<_>))")]
        public void Reads_generic_names(string effect, string expected) => Reads_effects(effect, expected);

        [Fact]
        public void Rejects_braces()
        {
            const string text = "rule OLD1 \"Title\" {\n    forbid reference System.Console\n}\n";

            Assert.NotEmpty(Parser.Parse(text).Diagnostics);
        }

        /// <summary>An effect, parsed in a rule of its own.</summary>
        private static NosfyGrammar.EffectSyntax ParseEffect(string effect, bool allowErrors = false)
        {
            var result = Parser.Parse($"rule TEST1 \"Title\"\n    {effect}\n");

            if (!allowErrors)
            {
                Assert.Empty(result.Diagnostics.Select(d => d.Message));
            }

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
            NosfyGrammar.AddAttributeFixActionFixActionSyntax a => $"add [{a.AttributeCode!.Text}] {Place(a.FixPlace)}",
            NosfyGrammar.RemoveAttributeFixActionFixActionSyntax a => $"remove [{a.TypeRef}] {Place(a.FixPlace)}",
            NosfyGrammar.AddModifierFixActionFixActionSyntax a => $"add {a.Modifier.ToString()!.ToLowerInvariant()} {Place(a.FixPlace)}",
            NosfyGrammar.RemoveModifierFixActionFixActionSyntax a => $"remove {a.Modifier.ToString()!.ToLowerInvariant()} {Place(a.FixPlace)}",
            NosfyGrammar.SubstituteFixActionFixActionSyntax a => $"substitute {Text(a.Template!)}",
            NosfyGrammar.CustomFixActionFixActionSyntax a => $"custom {a.Identifier!.Text}",
            null => "(error)",
        };

        private static string Text(NosfyGrammar.TemplateSyntax template) => template.Choice switch
        {
            NosfyGrammar.StringToken s => s.Text,
            NosfyGrammar.InlineCodeToken s => s.Text,
            NosfyGrammar.CodeBlockToken c => c.Text,
            null => "(error)",
        };

        /// <summary>A fix place, as in "to type", or Default without one.</summary>
        private static string Place(NosfyGrammar.FixPlaceSyntax? place) => place?.Node.Words() ?? "Default";

        /// <summary>
        /// A compact rendering of an effect, for assertions: the occurrence, then each clause as
        /// its word around its line, as in inside(method), joined by "; ".
        /// </summary>
        internal static string Show(NosfyGrammar.EffectSyntax effect)
        {
            var parts = new List<string>();
            if (effect.Occurrence is { } occurrence)
            {
                parts.Add(Show(occurrence, null));
            }

            foreach (var line in effect.Lines)
            {
                parts.Add(line.Value switch
                {
                    NosfyGrammar.EffectLineSyntax { Choice.Value: NosfyGrammar.ClauseSyntax clause } => Show(clause),
                    NosfyGrammar.EffectLineSyntax { Choice.Value: NosfyGrammar.LineSyntax test } when !test.Broken => Show(test),
                    _ => "error",
                });
            }

            return string.Join("; ", parts);
        }

        private static string Show(NosfyGrammar.OccurrenceSyntax occurrence, NosfyGrammar.BlockSyntax? block)
        {
            var shown = occurrence.Choice?.Value switch
            {
                NosfyGrammar.ReferenceOccurrenceOccurrenceSyntax reference => $"reference({Show(reference.Tests!)}{Under(block)})",
                NosfyGrammar.ConversionOccurrenceOccurrenceSyntax conversion => $"conversion({string.Join(", ", conversion.Testses.Select(Show))}{Under(block)})",
                NosfyGrammar.PartSyntax part => Show(part) + Under(block),
                _ => "error",
            };
            return shown;
        }

        private static string Show(NosfyGrammar.PartSyntax part) => part.Choice?.Value switch
        {
            NosfyGrammar.NamePartPartSyntax name => $"name({string.Join(" ", name.Facets.Select(f => f.Node.Words().Replace(" ", "")))})",
            NosfyGrammar.ModifierPartPartSyntax or NosfyGrammar.AccessPartPartSyntax => part.Node.Words().Replace(" ", ""),
            NosfyGrammar.AttributePartPartSyntax attribute => $"[{attribute.TypeRef}]",
            NosfyGrammar.FilePartPartSyntax => part.Node.Words().Replace(" ", ""),
            NosfyGrammar.BasePartPartSyntax bases => $"base({string.Join(", ", bases.Tests!.Tests.Select(Show))})",
            _ => "error",
        };

        private static string Show(NosfyGrammar.ClauseSyntax clause)
        {
            var word = clause.Node.First(NosfyGrammar.Kind.ClauseWord) is { } node ? node.Words() : "error";
            return $"{(clause.Not ? "not " : "")}{word}({(clause.Line is { } line && !line.Broken ? Show(line) : "error")})";
        }

        /// <summary>The lines under a line, in brackets after it; nothing without any.</summary>
        private static string Under(NosfyGrammar.BlockSyntax? block) =>
            block == null ? "" : $" [{string.Join("; ", block.Lines.Select(Show))}]";

        /// <summary>
        /// A compact rendering of lines, for assertions: each line, then the lines under it in
        /// brackets, joined by "; ". A line that didn't parse is "error".
        /// </summary>
        internal static string Show(IReadOnlyList<NosfyGrammar.BlockLine> lines) => string.Join("; ", lines.Select(Show));

        private static string Show(NosfyGrammar.BlockLine line) => line.Value switch
        {
            NosfyGrammar.LineSyntax read when !read.Broken => Show(read),
            _ => "error",
        };

        private static string Show(NosfyGrammar.LineSyntax line) => Show(line.Tests!) + Under(line.Block);

        private static string Show(NosfyGrammar.TestsSyntax tests) =>
            tests.Tests.Count == 1 ? Show(tests.Tests[0]) : $"or({string.Join(", ", tests.Tests.Select(Show))})";

        private static string Show(NosfyGrammar.TestSyntax test) => test.Choice?.Value switch
        {
            NosfyGrammar.NotTestTestSyntax { Test.Choice.Value: NosfyGrammar.DeclarationHeaderSyntax header } => Show(header, notFirst: true),
            NosfyGrammar.NotTestTestSyntax not => $"not({Show(not.Test!)})",
            NosfyGrammar.EitherTestTestSyntax => "either",
            NosfyGrammar.ExceptTestTestSyntax => "except",
            NosfyGrammar.BaseTestTestSyntax b => $"base({Show(b.Test!)})",
            NosfyGrammar.AnyTestTestSyntax { Test: null } => "any",
            NosfyGrammar.AnyTestTestSyntax any => $"any({Show(any.Test!)})",
            NosfyGrammar.DeclaredInTestTestSyntax declared => $"declared in({Show(declared.Test!)})",
            NosfyGrammar.ReturnsTestTestSyntax returns => $"returns({Show(returns.Test!)})",
            NosfyGrammar.CustomTestTestSyntax custom => $"custom {custom.Identifier!.Text}",
            NosfyGrammar.ExpressionTestTestSyntax => "expression",
            NosfyGrammar.DeclarationHeaderSyntax header => Show(header, notFirst: false),
            NosfyGrammar.NameRefTestSyntax reference => reference.Pattern!.ToString() + (reference.Parameters is { } parameters ? Show(parameters) : ""),
            _ => "error",
        };

        /// <summary>A shared line's tests, each with its 'not'; a name's facets side by side as name(…).</summary>
        private static string Show(NosfyGrammar.DeclarationHeaderSyntax header, bool notFirst)
        {
            var items = new[] { (Not: notFirst, Part: header.HeaderPart!) }.Concat(header.HeaderItems.Select(i => (i.Not, Part: i.HeaderPart!))).ToList();
            var shown = new List<string>();
            for (var i = 0; i < items.Count; i++)
            {
                var (not, part) = items[i];
                string text;
                if (part.Choice?.Value is NosfyGrammar.FacetSyntax)
                {
                    var facets = new List<string>();
                    for (; i < items.Count && items[i].Part.Choice?.Value is NosfyGrammar.FacetSyntax && (facets.Count == 0 || !items[i].Not); i++)
                    {
                        facets.Add(items[i].Part.Node.Words().Replace(" ", ""));
                    }

                    i--;
                    text = $"name({string.Join(" ", facets)})";
                }
                else if (part.Choice?.Value is NosfyGrammar.FacetGroupHeaderPartHeaderPartSyntax group)
                {
                    text = $"name({string.Join(" ", group.Facets.Select(f => f.Node.Words().Replace(" ", "")))})";
                }
                else
                {
                    text = part.Choice?.Value is NosfyGrammar.AttributeHeaderPartHeaderPartSyntax a ? $"[{a.TypeRef}]" : part.Node.Words().Replace(" ", "");
                }

                shown.Add(not ? $"not({text})" : text);
            }

            return string.Join(" ", shown) + (header.Parameters is { } list ? Show(list) : "");
        }

        private static string Show(NosfyGrammar.ParametersSyntax parameters) =>
            $"({string.Join(", ", parameters.Parameters.Select(p => p.Choice?.Value is NosfyGrammar.TypeRefSyntax type ? type.ToString() : ".."))})";
    }
}
