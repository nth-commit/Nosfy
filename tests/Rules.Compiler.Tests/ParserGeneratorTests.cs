using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Rules.Compiler.Tests
{
    /// <summary>The parser generator on small grammars of its own, over a token type of the test's.</summary>
    public class ParserGeneratorTests
    {
        private const string Source = """
            using Rules.ParserGenerator;

            namespace Demo
            {
                [ATTRIBUTE("demo.ebnf", Terminals = new[] { TERMINALS }OPTIONS)]
                public static partial class DemoGrammar
                {
                    HOOKS
                }
            }
            """;

        /// <summary>The partial methods every grammar class with a parser implements: here, keeping the generator's words.</summary>
        private const string Hooks = """
            private static partial string? ExpectedLabel(Expectation at) => null;
            private static partial string? FoundLabel(Token token) => null;
            """;

        [Fact]
        public void Generates_a_parser_that_compiles()
        {
            var (compilation, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\nItem ::= 'a' Name | 'b'\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.NotNull(compilation.GetTypeByMetadataName("Demo.DemoGrammar+ItemSyntax"));
        }

        [Fact]
        public void Reports_choices_two_tokens_do_not_decide()
        {
            var (_, diagnostics) = Run("List ::= 'a' 'b' 'c' | 'a' 'b' 'd'\n");

            Assert.Equal(
                new[] { "PG003: demo.ebnf, looking 2 tokens ahead: List: 'a' 'b' 'c' | 'a' 'b' 'd': both start 'a' 'b'" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Looks_as_far_ahead_as_it_is_told()
        {
            const string grammar = "List ::= 'a' 'b' 'c' | 'a' 'b' 'd'\n";
            var (compilation, diagnostics) = Run(grammar, lookahead: 3);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains("(At(0, \"'a'\") && ((At(1, \"'b'\") && (At(2, \"'c'\")))))", string.Concat(compilation.SyntaxTrees.Select(t => t.ToString())));
        }

        [Fact]
        public void Reports_a_lookahead_below_one()
        {
            var (_, diagnostics) = Run("List ::= 'a'\n", lookahead: 0);

            Assert.Equal(new[] { "PG005: Lookahead is 0; a parser looks at least one token ahead" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Parses_an_input_as_the_first_production()
        {
            var (compilation, diagnostics) = Run("Item ::= 'a' Name | 'b'\nList ::= Item ( NEWLINE Item )*\n");

            Assert.Empty(diagnostics);
            Assert.Contains("Parses a whole input as Item.", Generated(compilation));
            Assert.DoesNotContain("Parse_List", Generated(compilation));
        }

        [Fact]
        public void Reports_a_grammar_with_no_productions()
        {
            var (_, diagnostics) = Run("/* nothing */\n");

            Assert.Equal(new[] { "PG002: demo.ebnf: grammar: it defines no productions" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_a_grammar_it_cannot_read()
        {
            var (_, diagnostics) = Run("List ::= Missing\n");

            Assert.Equal(new[] { "PG002: demo.ebnf: grammar: undefined productions: Missing" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_a_missing_grammar_file()
        {
            var (_, diagnostics) = Run(grammar: null);

            Assert.Equal(new[] { "PG001: No AdditionalFiles item is named 'demo.ebnf'" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Gives_a_choice_of_productions_a_union()
        {
            var (compilation, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\nItem ::= Pair | Single\nPair ::= 'a' Name\nSingle ::= 'b'\n");
            var generated = Generated(compilation);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains("public union ItemChoice(PairSyntax, SingleSyntax);", generated);
            Assert.Equal("ItemChoice?", Property(compilation, "ItemSyntax", "Choice"));
            Assert.DoesNotContain("ListChoice", generated);
            Assert.Contains("public union Syntax(ErrorSyntax, MisplacedSyntax, ItemSyntax, ListSyntax, PairSyntax, SingleSyntax)", generated);
            Assert.Contains("case Kind.Misplaced: return new Syntax(new MisplacedSyntax(node));", generated);
            Assert.Contains("internal interface IUnion", generated);
        }

        [Fact]
        public void Lists_a_nodes_lines_with_the_errors_in_their_place()
        {
            var (compilation, diagnostics) = Run(
                "Block ::= 'block' Name INDENT Let ( NEWLINE Let )* ( NEWLINE Print )* DEDENT\nLet ::= 'let' Name\nPrint ::= 'print' Name\n",
                terminals: "\"Name\", \"NEWLINE\", \"INDENT\", \"DEDENT\"");
            var generated = Generated(compilation);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains("public union BlockLine(global::Demo.DemoGrammar.LetSyntax, global::Demo.DemoGrammar.PrintSyntax, global::Demo.DemoGrammar.ErrorSyntax, global::Demo.DemoGrammar.MisplacedSyntax)", generated);
            Assert.Equal("IReadOnlyList<BlockLine>", Property(compilation, "BlockSyntax", "Lines"));
            Assert.Equal("IReadOnlyList<LetSyntax>", Property(compilation, "BlockSyntax", "Lets"));
            Assert.Empty(compilation.GetTypeByMetadataName("Demo.DemoGrammar+LetSyntax")!.GetMembers("Lines"));
        }

        [Fact]
        public void Lists_lines_in_place_of_a_field_named_lines()
        {
            var (compilation, diagnostics) = Run(
                "List ::= 'list' INDENT Line ( NEWLINE Line )* DEDENT\nLine ::= 'x' Name\n",
                terminals: "\"Name\", \"NEWLINE\", \"INDENT\", \"DEDENT\"");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal("IReadOnlyList<ListLine>", Property(compilation, "ListSyntax", "Lines"));
        }

        [Fact]
        public void Gives_a_choice_of_keywords_an_enum()
        {
            var (compilation, diagnostics) = Run("List ::= Level ( NEWLINE Level )*\nLevel ::= 'low' | 'very' 'high' | Extra\nExtra ::= 'upper_snake' | 'none'\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(new[] { "Low", "VeryHigh", "UpperSnake", "None" }, Members(compilation, "Level"));
            Assert.Equal("Level", Property(compilation, "LevelSyntax", "Value"));
            Assert.Equal("IReadOnlyList<Level>", Property(compilation, "ListSyntax", "Levels"));
        }

        [Fact]
        public void Names_options_by_their_leading_keywords()
        {
            var (compilation, diagnostics) = Run(
                "List ::= Action ( NEWLINE Action )*\n"
                + "Action ::= 'add' 'attribute' Name | 'add' Mod | 'remove' Mod 'now'? | 'rename' 'to' Name | '(' Name ')' /*= Grouped */ | Name\n"
                + "Mod ::= 'public' | 'private'\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains(
                "public union ActionChoice(AddAttributeActionSyntax, AddModActionSyntax, RemoveActionSyntax, RenameActionSyntax, GroupedActionSyntax, NameToken);",
                Generated(compilation));
            Assert.Equal("NameToken?", Property(compilation, "AddAttributeActionSyntax", "Name"));
            Assert.Equal("Mod?", Property(compilation, "AddModActionSyntax", "Mod"));
            Assert.Equal("bool", Property(compilation, "RemoveActionSyntax", "Now"));
            Assert.Empty(compilation.GetTypeByMetadataName("Demo.DemoGrammar+ActionSyntax")!.GetMembers("Name"));
        }

        [Fact]
        public void Gives_keywords_inside_a_production_a_kind()
        {
            var (compilation, diagnostics) = Run(
                "List ::= Effect ( NEWLINE Locate )*\n"
                + "Effect ::= ( 'forbid' | 'require' | 'require' 'all' ) Name\n"
                + "Locate ::= 'in' Name | 'at' Name\n");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(new[] { "Forbid", "Require", "RequireAll" }, Members(compilation, "EffectKind"));
            Assert.Equal("EffectKind?", Property(compilation, "EffectSyntax", "Kind"));
            Assert.Contains("Node.HasRun(\"'require'\", \"'all'\") ? global::Demo.DemoGrammar.EffectKind.RequireAll :", Generated(compilation));
            Assert.Equal(new[] { "In", "At" }, Members(compilation, "LocateKind"));
            Assert.Equal("NameToken?", Property(compilation, "LocateSyntax", "Name"));
            Assert.DoesNotContain("LocateChoice", Generated(compilation));
        }

        [Fact]
        public void Reports_generated_types_that_clash()
        {
            var (_, diagnostics) = Run("List ::= Setting ( NEWLINE Setting )*\nSetting ::= 'severity' Name | 'help' SeveritySetting\nSeveritySetting ::= Name\n");

            Assert.Equal(
                new[] { "PG006: demo.ebnf: more than one generated type would be named SeveritySettingSyntax; rename a production, or name an option with /*= Name */" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Reports_an_option_name_outside_a_choice()
        {
            var (_, diagnostics) = Run("List ::= 'a' Name /*= Pair */\n");

            Assert.Equal(new[] { "PG002: demo.ebnf: grammar: the option name Pair in List follows no option of a choice" }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Writes_only_the_token_types_for_a_lexer()
        {
            // Two tokens don't decide List's choice, which matters only to a parser.
            var (compilation, diagnostics) = Run("List ::= 'a' 'b' Name | 'a' 'b' '(' Name ')'\n", attribute: "GeneratedLexer");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Equal(
                new[] { "DemoGrammar.Tokens.g.cs", "GeneratedAttributes.g.cs" },
                compilation.SyntaxTrees.Select(t => System.IO.Path.GetFileName(t.FilePath)).Where(f => f.EndsWith(".g.cs", System.StringComparison.Ordinal)).OrderBy(f => f, System.StringComparer.Ordinal));
            var grammar = compilation.GetTypeByMetadataName("Demo.DemoGrammar")!;
            Assert.Equal(
                new[] { "IsKeyword", "Keywords", "Punctuation", "Span", "Token", "TokenKind" },
                grammar.GetMembers().Where(m => m.DeclaredAccessibility == Accessibility.Public && !m.IsImplicitlyDeclared && m is not IMethodSymbol { MethodKind: MethodKind.PropertyGet }).Select(m => m.Name).Distinct().OrderBy(n => n, System.StringComparer.Ordinal));
            Assert.Contains("Keywords { get; } = new string[] { \"a\", \"b\" };", Generated(compilation));
        }

        [Fact]
        public void Reports_a_class_with_both_attributes()
        {
            var (_, diagnostics) = Run("List ::= Name\n", extra: """
                namespace Demo
                {
                    [Rules.ParserGenerator.GeneratedLexer("demo.ebnf")]
                    public static partial class DemoGrammar
                    {
                    }
                }
                """);

            Assert.Equal(
                new[] { "PG008: A class has both [GeneratedLexer] and [GeneratedParser]; [GeneratedParser] writes the token types too, so keep only it" },
                diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        /// <summary>The type of a property of a generated type, as C# writes it, without the class's name.</summary>
        private static string Property(Compilation compilation, string type, string property) =>
            compilation.GetTypeByMetadataName("Demo.DemoGrammar+" + type)!.GetMembers(property).OfType<IPropertySymbol>().Single().Type
                .ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

        /// <summary>The members of a generated enum.</summary>
        private static string[] Members(Compilation compilation, string type) =>
            compilation.GetTypeByMetadataName("Demo.DemoGrammar+" + type)!.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).Select(f => f.Name).ToArray();

        /// <summary>The generated parser and union types, without the attribute's source.</summary>
        private static string Generated(Compilation compilation) => string.Concat(compilation.SyntaxTrees
            .Where(t => t.FilePath.EndsWith(".g.cs", System.StringComparison.Ordinal) && !t.FilePath.EndsWith("GeneratedAttributes.g.cs", System.StringComparison.Ordinal))
            .Select(t => t.ToString()));

        /// <summary>
        /// A grammar's comments land in the generated doc comments and nowhere else: a
        /// production's after it, an option's after the option. A <c>/*: "label" */</c> comment
        /// is an ordinary comment.
        /// </summary>
        [Fact]
        public void Comments_land_in_the_docs_alone()
        {
            const string Grammar = """
                File ::= Line ( NEWLINE Line )*
                Line ::= /*: "a statement" */ 'let' Name '=' Number   /* binds a name */
                       | 'print' Name                                /* writes the value */
                         /* One statement per line. */

                /* A heading, after a blank line, which is no production's. */
                """;
            const string Plain = """
                File ::= Line ( NEWLINE Line )*
                Line ::= 'let' Name '=' Number
                       | 'print' Name
                """;
            const string Terminals = "\"Name\", \"Number\", \"NEWLINE\"";

            var (commented, diagnostics) = Run(Grammar, terminals: Terminals);
            var code = Generated(commented);

            Assert.Empty(diagnostics);
            Assert.Contains("/// <remarks>\n        /// One statement per line.\n        /// </remarks>\n        public sealed partial class LineSyntax", code.Replace("\r", ""));
            Assert.Contains("/// binds a name\n        /// </remarks>\n        public sealed partial class LetLineSyntax", code.Replace("\r", ""));
            Assert.Contains("/// writes the value\n        /// </remarks>\n        public sealed partial class PrintLineSyntax", code.Replace("\r", ""));
            Assert.DoesNotContain("heading", code);
            Assert.DoesNotContain("a statement", code);
            Assert.Equal(new[] { "Line_Choice", "Line_Let", "Line_Let_Name", "Line_Equals", "Line_Number", "Line_Print", "Line_Print_Name" }, Members(commented, "Position").Where(m => m.StartsWith("Line_", System.StringComparison.Ordinal)));

            // Without the comments, only the doc comments differ.
            var (plain, _) = Run(Plain, terminals: Terminals);
            Assert.Equal(WithoutDocs(Generated(plain)), WithoutDocs(code));
        }

        private static string WithoutDocs(string code) =>
            string.Join("\n", code.Replace("\r", "").Split('\n').Where(l => !l.TrimStart().StartsWith("///", System.StringComparison.Ordinal)));

        [Fact]
        public void Writes_the_token_kinds_keywords_and_punctuation()
        {
            var (compilation, diagnostics) = Run("List ::= Item ( NEWLINE Item )*\nItem ::= 'let' Name '=' Name | 'print' '(' Name ')' | '**'\n");
            var generated = Generated(compilation);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            var kinds = compilation.GetTypeByMetadataName("Demo.DemoGrammar+TokenKind")!.GetMembers().OfType<IFieldSymbol>().Select(f => f.Name);
            Assert.Equal(new[] { "EndOfFile", "Error", "Keyword", "Punctuation", "Name", "Newline" }, kinds);
            Assert.Contains("Keywords { get; } = new string[] { \"let\", \"print\" };", generated);
            Assert.Contains("Punctuation { get; } = new string[] { \"**\", \"(\", \")\", \"=\" };", generated);
            Assert.Contains("case \"Name\": return KindOf(token) == TokenKind.Name;", generated);
        }

        [Theory]
        [InlineData("\"Name\", \"Name\"", "PG007: Terminal 'Name': it is listed twice")]
        [InlineData("\"Name\", \"Error\"", "PG007: Terminal 'Error': TokenKind.Error is always there; name the terminal something else")]
        public void Reports_a_bad_terminal(string terminals, string expected)
        {
            var (_, diagnostics) = Run("List ::= Name\n", terminals: terminals);

            Assert.Equal(new[] { expected }, diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}"));
        }

        [Fact]
        public void Writes_a_token_the_grammar_can_word()
        {
            var (compilation, diagnostics) = Run("List ::= Name\n", hooks: false, extra: """
                namespace Demo
                {
                    public static partial class DemoGrammar
                    {
                        private static partial string? ExpectedLabel(Expectation at) => at switch
                        {
                            TokenKind.Name => "a name",
                            Position.List_Name => "the list's name",
                            Kind.List => "a list",
                            _ => null,
                        };

                        private static partial string? FoundLabel(Token token) => token.Kind == TokenKind.Name ? "name " + token.Text : null;
                    }
                }
                """);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            Assert.Contains("public string Describe() => FoundLabel(this) ?? Kind switch", Generated(compilation));
            var token = compilation.GetTypeByMetadataName("Demo.DemoGrammar+Token")!;
            Assert.True(token.IsReadOnly && token.IsValueType);
            Assert.Equal(
                new[] { "Kind", "Text", "Span" },
                token.GetMembers().OfType<IPropertySymbol>().Select(p => p.Name));
        }

        [Fact]
        public void Writes_a_span_that_a_partial_part_can_convert()
        {
            var (compilation, diagnostics) = Run("List ::= Name\n", extra: """
                namespace Demo
                {
                    public static partial class DemoGrammar
                    {
                        public readonly partial struct Span
                        {
                            public static implicit operator (int, int)(Span span) => (span.Start, span.Length);
                        }

                        public static (int, int) Of(Token token) => token.Span;
                    }
                }
                """);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            var span = compilation.GetTypeByMetadataName("Demo.DemoGrammar+Span")!;
            Assert.True(span.IsReadOnly && span.IsValueType);
            Assert.Equal(
                new[] { "Start", "Length", "End" },
                span.GetMembers().OfType<IPropertySymbol>().Select(p => p.Name));
        }

        private static (Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics) Run(
            string? grammar, int? lookahead = null, string terminals = "\"Name\", \"NEWLINE\"", string? extra = null, string attribute = "GeneratedParser", bool hooks = true)
        {
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            var source = Source
                .Replace("HOOKS", hooks && attribute == "GeneratedParser" ? Hooks : "")
                .Replace("ATTRIBUTE", attribute)
                .Replace("TERMINALS", terminals)
                .Replace("OPTIONS", (lookahead is { } k ? $", Lookahead = {k}" : ""));
            var compilation = CSharpCompilation.Create(
                "Demo",
                new[] { source, extra }.Where(t => t != null).Select(t => CSharpSyntaxTree.ParseText(t!, parse)),
                TestReferences.Platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var texts = grammar == null ? ImmutableArray<AdditionalText>.Empty : ImmutableArray.Create<AdditionalText>(new Text("/repo/demo.ebnf", grammar));
            var driver = CSharpGeneratorDriver.Create(
                new[] { new Rules.ParserGenerator.ParserGenerator().AsSourceGenerator() },
                texts,
                parse);
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            return (output, diagnostics);
        }

        private sealed class Text : AdditionalText
        {
            private readonly string _text;

            public Text(string path, string text)
            {
                Path = path;
                _text = text;
            }

            public override string Path { get; }

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(_text);
        }
    }
}
