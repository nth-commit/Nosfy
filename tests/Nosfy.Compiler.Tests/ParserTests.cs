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
        [InlineData("samples/Json.nosfy")]
        [InlineData("samples/Minimal/Rules/Minimal.nosfy")]
        public void Parses_every_sample_without_diagnostics(string path)
        {
            var result = Parser.Parse(Repository.Read(path));

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            Assert.NotNull(result.File);
            Assert.NotEmpty(result.File!.Rules);
        }

        /// <summary>A test nests up to MaxDepth levels; a deeper one is one syntax error at the first token too deep.</summary>
        [Theory]
        [InlineData("base(", ")")]
        [InlineData("A.B<", ">")]
        [InlineData("A.B.M(", ")")]
        public void A_test_nested_too_deep_is_one_error(string open, string close)
        {
            string Nested(int depth) => "selector S = is=" + string.Concat(Enumerable.Repeat(open, depth)) + "$T" + string.Concat(Enumerable.Repeat(close, depth)) + "\n";

            Assert.Empty(Parser.Parse(Nested(16)).Diagnostics);
            var error = Assert.Single(Parser.Parse(Nested(17)).Diagnostics);
            Assert.Equal("Nested more than 16 deep", error.Message);
            Assert.Equal(Nested(17).IndexOf('$'), error.Span.Start);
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
            Assert.StartsWith("reference(System.DateTime.Now|", Show(body.Effect));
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
        [InlineData("forbid reference System.Console|System.IO.File", "reference(System.Console|System.IO.File)")]
        [InlineData("forbid reference any", "reference(any)")]
        [InlineData("forbid reference Contoso.**.Infrastructure", "reference(Contoso.**.Infrastructure)")]
        [InlineData("forbid reference **.Main", "reference(**.Main)")]
        [InlineData("forbid reference System.Console.WriteLine(string)", "reference(System.Console.WriteLine(string))")]
        [InlineData("forbid reference System.String.Join(.., char, ..)", "reference(System.String.Join(.., char, ..))")]
        [InlineData("forbid reference System.Console\n        inside method\n            where not modifier=static", "reference(System.Console); inside(method) [where(not(modifier=static))]")]
        [InlineData("forbid reference System.Console\n        not inside Contoso.Cli or Contoso.Tools", "reference(System.Console); not inside(or(Contoso.Cli, Contoso.Tools))")]
        [InlineData("forbid reference type\n        where is=System.IO.*\n        not where is=System.IO.Path\n        inside method", "reference(type); where(is=System.IO.*); not where(is=System.IO.Path); inside(method)")]
        [InlineData("forbid attribute System.Obsolete\n        on method\n        inside Contoso.**", "attribute System.Obsolete; on(method); inside(Contoso.**)")]
        [InlineData("forbid attribute any(System.Obsolete)\n        on method", "attribute any(System.Obsolete); on(method)")]
        [InlineData("require modifier sealed\n        on class\n        where access=public modifier=static", "modifier sealed; on(class); where(access=public modifier=static)")]
        [InlineData("require name_prefix=\"I\"|\"T\" name_case=pascal_case\n        on interface", "name(name_prefix=I|T name_case=pascal_case); on(interface)")]
        [InlineData("require file \"{name}.cs\"\n        on type", "file {name}.cs; on(type)")]
        [InlineData("require base Contoso.IHandler<$T>|Contoso.IHandler<$T, _>\n        on class\n        where base=Contoso.IValidator<$T>", "base Contoso.IHandler<$T>|Contoso.IHandler<$T, _>; on(class); where(base=Contoso.IValidator<$T>)")]
        [InlineData("forbid conversion any(System.Linq.IQueryable) to any(System.Collections.IEnumerable)\n        not inside expression\n        not via System.Linq.Queryable.*", "conversion(any(System.Linq.IQueryable), any(System.Collections.IEnumerable)); not inside(expression); not via(System.Linq.Queryable.*)")]
        [InlineData("forbid reference System.Threading.Tasks.Task.Wait\n        where custom=InAsyncCode", "reference(System.Threading.Tasks.Task.Wait); where(custom=InAsyncCode)")]
        [InlineData("forbid reference property\n        where return=any(System.Threading.Tasks.Task)", "reference(property); where(return=any(System.Threading.Tasks.Task))")]
        [InlineData("forbid reference any\n        where declared_in=Contoso.Legacy", "reference(any); where(declared_in=Contoso.Legacy)")]
        [InlineData("forbid reference method\n        where attribute=Xunit.Fact", "reference(method); where(attribute=Xunit.Fact)")]
        [InlineData("forbid reference field\n        where access=private_protected", "reference(field); where(access=private_protected)")]
        [InlineData("forbid reference local_function", "reference(local_function)")]
        [InlineData("forbid reference type\n        where not is=nested", "reference(type); where(not(is=nested))")]
        [InlineData("forbid reference method\n        where is=method or is=property", "reference(method); where(or(is=method, is=property))")]
        [InlineData("forbid reference method\n        where parameters=(.., string|char, ..)", "reference(method); where(parameters=(.., string|char, ..))")]
        [InlineData("forbid reference method\n        where attribute=Xunit.Fact access=public not modifier=async", "reference(method); where(attribute=Xunit.Fact access=public not(modifier=async))")]
        [InlineData("forbid reference class\n        where not name_prefix=\"I\" file=\"*.g.cs\"", "reference(class); where(not(name_prefix=I) file=*.g.cs)")]
        [InlineData("forbid reference method\n        where is=method\n        where access=public", "reference(method); where(is=method); where(access=public)")]
        [InlineData("forbid reference method\n        where Awaitable", "reference(method); where(Awaitable)")]
        [InlineData("forbid reference method\n        where is=\n            |System.Console.WriteLine\n            |System.Console.ReadLine|System.Console.Read", "reference(method); where(is=System.Console.WriteLine|System.Console.ReadLine|System.Console.Read)")]
        [InlineData("forbid reference method\n        where is=Contoso.A|\n            Contoso.B|\n            Contoso.C", "reference(method); where(is=Contoso.A|Contoso.B|Contoso.C)")]
        public void Reads_effects(string effect, string expected)
        {
            Assert.Equal(expected, Show(ParseEffect(effect, allowErrors: expected.Contains("error"))));
        }

        [Fact]
        public void Reads_selectors_with_examples()
        {
            const string text =
                "selector Handler\n" +
                "    base=MediatR.IRequestHandler<_, _>\n" +
                "    not modifier=abstract\n" +
                "    example ```\n" +
                "        class [|H|] { }\n" +
                "        ```\n" +
                "    nonexample \"abstract\" ```\n" +
                "        abstract class H { }\n" +
                "        ```\n" +
                "\n" +
                "selector Entry = is=class modifier=static\n" +
                "    example ```\n" +
                "        static class [|Program|] { }\n" +
                "        ```\n";

            var result = Parser.Parse(text);

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            var selectors = result.File!.Selectors;
            Assert.Equal("Handler", selectors[0].Identifier!.Text);
            Assert.Equal("base=MediatR.IRequestHandler<_, _>; not(modifier=abstract)", Show(selectors[0].FilterLines));
            Assert.Equal(2, selectors[0].Examples.Count);
            Assert.True(selectors[1].OneLine);
            Assert.Equal("is=class modifier=static", Show(selectors[1].Filters!));
            Assert.Single(selectors[1].Examples);
        }

        [Theory]
        [InlineData("forbid reference List<int>", "'List' is not qualified")]
        [InlineData("forbid reference **", "needs a dotted name")]
        [InlineData("forbid reference System.Console or", "Expected a value, such as a kind, a name or 'any(System.Exception)', found the end of the line")]
        [InlineData("forbid System.Console", "write 'reference' before it, as in 'forbid reference System.Console'")]
        [InlineData("forbid\n        reference System.Console", "A 'forbid' needs what it forbids on its line")]
        [InlineData("forbid reference type\n        where is=method or is=property access=public", "Each side of 'or' is one filter")]
        [InlineData("forbid reference type\n        where Controller", "")]
        [InlineData("forbid reference type\n        where Handler", "No selector is named 'Handler', and a name alone as a filter is a selector's; declare one, as in 'selector Handler = is=class', or write 'is=' and a symbol's full name, as in 'is=Contoso.Orders.Handler'")]
        [InlineData("forbid reference type\n        where is=|System.Exception", "A '|' goes between two alternatives; one before the first starts the next line, after a '=' that ends its line")]
        [InlineData("forbid reference type\n        where System.Exception", "A name alone as a filter is a selector's, and 'System.Exception' names a symbol; write 'is=System.Exception'")]
        [InlineData("forbid reference type\n        where class", "A filter is 'key=value', or a selector's name; for a kind, write 'is=class'")]
        [InlineData("forbid reference type\n        where static", "A filter is 'key=value', or a selector's name; for a keyword the declaration writes, write 'modifier=static'")]
        [InlineData("forbid reference type\n        where is=class\n            modifier=static", "A 'where' line has no lines under it; for more filters, write them on this line or on a second 'where' line")]
        [InlineData("forbid reference type\n        where is=\n        where modifier=static", "'is=' ends its line, so its value is on the lines below, each starting with '|' and indented deeper than this line, as in '|System.DateTime.Now'")]
        [InlineData("forbid reference type\n        where is=\n        |System.Exception", "A line that starts with '|' continues the value on the line above, so it is indented deeper than the line the value starts on")]
        [InlineData("forbid reference type\n        where is=System.Exception|\n            |System.Attribute", "The line above ends with '|' and this one starts with it; write one '|' between two alternatives, at the end of a line or at the start of the next")]
        [InlineData("forbid reference method\n        where return=any System.Threading.Tasks.Task", "A value has no spaces; for a type or its subtypes, write 'any(System.Threading.Tasks.Task)'")]
        [InlineData("forbid reference method\n        where return=method", "'return=' tests a type, and 'method' is a kind of member")]
        [InlineData("forbid reference type\n        where is=System.Console | System.IO.File", "A value has no spaces outside brackets")]
        [InlineData("forbid reference type\n        where is= System.Console", "A value has no spaces outside brackets; write 'is=System.Console'")]
        [InlineData("forbid attribute System.Obsolete|System.ObsoleteAttribute\n        on method", "'attribute' on the verb's line takes one attribute; for several, use a 'case' for each")]
        [InlineData("forbid reference System.Console\n        inside not method", "'inside not' holds almost everywhere; for \"not inside a D\", write 'not inside D'")]
        [InlineData("forbid reference System.Console\n        outside method", "Expected a clause: 'on', 'inside', 'not inside', 'via', 'not via', 'of' or 'where', found identifier 'outside'")]
        [InlineData("require modifier sealed\n        not on class", "'on' lines are alternatives, so 'not' can't go before one; write 'not where is=class'")]
        [InlineData("require modifier sealed\n        where is=class\n        on class", "An unindented 'where' comes after the clauses; to filter one clause, indent it under that clause")]
        [InlineData("require modifier sealed\n        on class\n        inside Contoso.Domain\n        where is=class", "This 'where' could filter the 'on' or the 'inside'; indent it under the clause it filters")]
        [InlineData("forbid reference System.Console\n        inside method returns bool", "'inside' takes a kind or a name; filters go after 'where'")]
        [InlineData("forbid attribute System.Obsolete\n        on method", "")]
        public void Reports_test_errors(string effect, string message)
        {
            var diagnostics = NosfyGenerator.Compile("Test.nosfy", $"namespace Contoso\n\nselector Controller = is=class\n\nrule TEST1 \"Title\"\n    {effect}\n").Diagnostics.Where(d => d.IsError);

            if (message.Length == 0)
            {
                Assert.Empty(diagnostics);
                return;
            }

            Assert.Contains(message, Assert.Single(diagnostics).Message);
        }

        [Theory]
        [InlineData("forbid [System.Obsolete]", "For an attribute, write 'attribute=System.Obsolete'")]
        public void Reports_errors_that_point_to_the_new_form(string effect, string message) => Reports_test_errors(effect, message);

        [Fact]
        public void Reports_tests_after_a_selectors_examples()
        {
            const string text =
                "selector Handler\n" +
                "    is=class\n" +
                "    example ```\n" +
                "        class [|H|] { }\n" +
                "        ```\n" +
                "    modifier=sealed\n";

            var diagnostic = Assert.Single(SyntaxErrors(text));

            Assert.Equal("A selector's filters come before its examples", diagnostic.Message);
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
        [InlineData("add `[System.Obsolete]`", "add [System.Obsolete] Default")]
        [InlineData("add `[System.Obsolete(\"Use B\")]` to type", "add [System.Obsolete(\"Use B\")] to type")]
        [InlineData("remove attribute=System.Obsolete from type", "remove attribute=System.Obsolete from type")]
        [InlineData("remove attribute=any(System.Obsolete)", "remove attribute=any(System.Obsolete) Default")]
        [InlineData("add modifier=sealed to member", "add modifier=sealed to member")]
        [InlineData("remove modifier=static", "remove modifier=static Default")]
        [InlineData("add access=private_protected", "add access=private_protected Default")]
        [InlineData("remove access=internal from type", "remove access=internal from type")]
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
                "rule FIX1 \"Title\"\n    require modifier sealed\n        on class\n" +
                "    example \"open\" ```\n        class [|C|] { }\n        ```\n" +
                "    fix \"Seal it\"\n" +
                "        example \"open\" file=\"C.cs\" ```\n            class C { }\n            ```\n" +
                "        becomes ```\n            sealed class C { }\n            ```\n" +
                "    fix \"Other\"\n        add modifier=sealed\n" +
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
            var text = "rule FIX1 \"Title\"\n    forbid attribute System.Obsolete\n" + body;

            var diagnostic = Assert.Single(SyntaxErrors(text));

            Assert.StartsWith(message, diagnostic.Message);
            Assert.Equal(at, text.Substring(diagnostic.Span.Start, diagnostic.Span.Length));
        }

        [Theory]
        [InlineData("add", "Expected C# between backticks, as in 'add `[System.Obsolete]`' or 'modifier=' or 'access=', found the end of the line")]
        [InlineData("add static", "Expected C# between backticks, as in 'add `[System.Obsolete]`' or 'modifier=' or 'access=', found 'static'; write 'add modifier=static'")]
        [InlineData("substitute 42", "Expected a new name in quotes, C# between backticks, or a code block, found number 42")]
        [InlineData("remove", "Expected 'attribute=', as in 'remove attribute=System.Obsolete' or 'modifier=' or 'access=', found the end of the line")]
        [InlineData("add modifier=sealed to nowhere", "Expected 'member' or 'type', found identifier 'nowhere'")]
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
        [InlineData("forbid reference System.Collections.Generic.List<any(System.IO.Stream)>", "reference(System.Collections.Generic.List<any(System.IO.Stream)>)")]
        [InlineData("forbid reference System.Collections.Generic.List<not(string)|int>", "reference(System.Collections.Generic.List<not(string)|int>)")]
        [InlineData("forbid reference type\n        where base=System.Collections.Generic.IEnumerable<_>", "reference(type); where(base=System.Collections.Generic.IEnumerable<_>)")]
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
            NosfyGrammar.AddCodeFixActionFixActionSyntax a => $"add {Text(a.Template!)} {Place(a.FixPlace)}",
            NosfyGrammar.RemoveAttributeFixActionFixActionSyntax a => $"remove attribute={a.SymbolTest} {Place(a.FixPlace)}",
            NosfyGrammar.AddModifierFixActionFixActionSyntax a => $"add {a.Modifier!.Node.Words().Replace(" ", "")} {Place(a.FixPlace)}",
            NosfyGrammar.RemoveModifierFixActionFixActionSyntax a => $"remove {a.Modifier!.Node.Words().Replace(" ", "")} {Place(a.FixPlace)}",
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
        /// its word around its subjects, as in inside(method), with the `where` lines under it in
        /// brackets, joined by "; ".
        /// </summary>
        internal static string Show(NosfyGrammar.EffectSyntax effect)
        {
            var parts = new List<string>();
            if (effect.Occurrence is { } occurrence)
            {
                parts.Add(Show(occurrence));
            }

            foreach (var line in effect.Lines)
            {
                parts.Add(line.Value switch
                {
                    NosfyGrammar.ClauseSyntax { Choice: not null } clause => Show(clause),
                    _ => "error",
                });
            }

            return string.Join("; ", parts);
        }

        private static string Show(NosfyGrammar.OccurrenceSyntax occurrence) => occurrence.Choice?.Value switch
        {
            NosfyGrammar.ReferenceOccurrenceOccurrenceSyntax reference => $"reference({(reference.Subjects is { } subjects ? Show(subjects) : "")})",
            NosfyGrammar.ConversionOccurrenceOccurrenceSyntax conversion => $"conversion({string.Join(", ", conversion.Subjectses.Select(Show))})",
            NosfyGrammar.ValueOccurrenceOccurrenceSyntax value => $"value({(value.Subjects is { } subjects ? Show(subjects) : "")})",
            NosfyGrammar.PartSyntax part => Show(part),
            _ => "error",
        };

        private static string Show(NosfyGrammar.PartSyntax part) => part.Choice?.Value switch
        {
            NosfyGrammar.NamePartPartSyntax name => $"name({string.Join(" ", name.Facets.Select(f => f.Node.Words().Replace(" | ", "|").Replace(" = ", "=")))})",
            NosfyGrammar.AttributePartPartSyntax attribute => $"attribute {Show(attribute.SymbolTest!)}",
            NosfyGrammar.BasePartPartSyntax bases => $"base {Show(bases.SymbolTest!)}",
            _ => part.Node.Words(),
        };

        private static string Show(NosfyGrammar.ClauseSyntax clause) => clause.Choice?.Value switch
        {
            NosfyGrammar.PlaceClauseClauseSyntax place =>
                $"{(place.Not ? "not " : "")}{place.Node.First(NosfyGrammar.Kind.ClauseWord)!.Words()}({Show(place.Subjects!)}){Under(place.WhereBlock?.Wheres)}",
            NosfyGrammar.WhereSyntax where => Show(where),
            _ => "error",
        };

        private static string Show(NosfyGrammar.WhereSyntax where) =>
            $"{(where.Not ? "not " : "")}where({(where.Filters is { } filters && !Broken(filters.Node) ? Show(filters) : "error")})";

        /// <summary>The `where` lines under a clause, in brackets after it; nothing without any.</summary>
        private static string Under(IReadOnlyList<NosfyGrammar.WhereSyntax>? wheres) =>
            wheres == null ? "" : $" [{string.Join("; ", wheres.Select(Show))}]";

        /// <summary>
        /// A compact rendering of lines of filters, for assertions: each line, joined by "; ".
        /// A line that didn't parse is "error".
        /// </summary>
        internal static string Show(IReadOnlyList<NosfyGrammar.FilterLineSyntax?> lines) =>
            string.Join("; ", lines.Select(line => line is { Filters: { } filters } read && !Broken(filters.Node)
                ? Show(filters)
                : "error"));

        internal static string Show(NosfyGrammar.FiltersSyntax filters) =>
            string.Join(" ", filters.FilterChains.Select(chain => chain.Filters.Count == 1 ? Show(chain.Filters[0]) : $"or({string.Join(", ", chain.Filters.Select(Show))})"));

        private static string Show(NosfyGrammar.FilterSyntax filter) => filter.Choice?.Value switch
        {
            NosfyGrammar.NotFilterFilterSyntax not => $"not({Show(not.Filter!)})",
            NosfyGrammar.IsFilterFilterSyntax f => $"is={Show(f.SymbolTest!)}",
            NosfyGrammar.AttributeFilterFilterSyntax f => $"attribute={Show(f.SymbolTest!)}",
            NosfyGrammar.ReturnFilterFilterSyntax f => $"return={Show(f.SymbolTest!)}",
            NosfyGrammar.BaseFilterFilterSyntax f => $"base={Show(f.SymbolTest!)}",
            NosfyGrammar.DeclaredInFilterFilterSyntax f => $"declared_in={Show(f.SymbolTest!)}",
            NosfyGrammar.ParametersFilterFilterSyntax f => $"parameters={Show(f.Parameters!)}",
            _ => filter.Node.Words().Replace(" ", ""),
        };

        private static string Show(NosfyGrammar.SubjectsSyntax subjects) =>
            subjects.SymbolTests.Count == 1 ? Show(subjects.SymbolTests[0]) : $"or({string.Join(", ", subjects.SymbolTests.Select(Show))})";

        private static string Show(NosfyGrammar.SymbolTestSyntax test) => string.Join("|", test.SymbolAlts.Select(Show));

        private static string Show(NosfyGrammar.SymbolAltSyntax alt) => alt.Choice?.Value switch
        {
            NosfyGrammar.NameTestSyntax name => name.Pattern!.ToString() + (name.Parameters is { } parameters ? Show(parameters) : ""),
            NosfyGrammar.AnySymbolSymbolAltSyntax { SymbolTest: { } operand } => $"any({Show(operand)})",
            NosfyGrammar.BaseSymbolSymbolAltSyntax { SymbolTest: { } operand } => $"base({Show(operand)})",
            NosfyGrammar.NotSymbolSymbolAltSyntax { SymbolTest: { } operand } => $"not({Show(operand)})",
            NosfyGrammar.DeclaredInSymbolSymbolAltSyntax { SymbolTest: { } operand } => $"declared_in({Show(operand)})",
            _ => alt.ToString(),
        };

        private static bool Broken(NosfyGrammar.Node node) => node.ErrorAtEnd() != null || TreeReading.Failed(node);

        private static string Show(NosfyGrammar.ParametersSyntax parameters) =>
            $"({string.Join(", ", parameters.Parameters.Select(p => p.Choice?.Value is NosfyGrammar.SymbolTestSyntax type ? Show(type) : ".."))})";
    }
}
