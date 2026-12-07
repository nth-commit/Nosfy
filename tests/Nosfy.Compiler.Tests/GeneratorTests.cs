using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Nosfy.ExampleRunner;

namespace Nosfy.Compiler.Tests
{
    public class GeneratorTests
    {
        private static readonly ImmutableArray<MetadataReference> PlatformReferences = TestReferences.Platform;

        private static readonly ImmutableArray<MetadataReference> RoslynReferences = new[] { typeof(Compilation), typeof(CSharpCompilation), typeof(Microsoft.CodeAnalysis.Workspace), typeof(System.Composition.ExportAttribute) }
            .Select(t => (MetadataReference)MetadataReference.CreateFromFile(t.Assembly.Location))
            .ToImmutableArray();

        /// <summary>The engine's sources, which build/Nosfy.targets compiles into every rule set.</summary>
        private static readonly Lazy<ImmutableArray<SyntaxTree>> EngineTrees = new Lazy<ImmutableArray<SyntaxTree>>(() =>
            Directory.GetFiles(Repository.Path("src/Nosfy.Engine"), "*.cs", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p))
                .ToImmutableArray());

        /// <summary>A rules project's own sources: the engine, and the project's code if it has any.</summary>
        private static ImmutableArray<SyntaxTree> ProjectTrees(IReadOnlyList<string>? code) =>
            code == null
                ? EngineTrees.Value
                : EngineTrees.Value.AddRange(code.Select((c, i) => CSharpSyntaxTree.ParseText(c, path: $"Project{i}.cs")));

        /// <summary>The C# files beside a rules file, which its rules project compiles with it; null when there are none.</summary>
        /// <summary>The C# beside a rules file, as its rules project would compile it.</summary>
        internal static IReadOnlyList<string>? ProjectCode(string rulesPath)
        {
            var files = Directory.GetFiles(Path.GetDirectoryName(Repository.Path(rulesPath))!, "*.cs", SearchOption.TopDirectoryOnly);
            return files.Length == 0 ? null : files.OrderBy(f => f, StringComparer.Ordinal).Select(File.ReadAllText).ToList();
        }

        [Fact]
        public void Compiles_the_minimal_sample_without_diagnostics()
        {
            var (generated, diagnostics) = Generate("samples/Minimal/Rules/Minimal.nosfy");

            Assert.Empty(diagnostics.Select(d => d.ToString()));
            var source = Assert.Single(generated);
            Assert.Contains("public sealed partial class Minimal : global::Nosfy.Engine.RuleSetAnalyzer", source);
            Assert.Contains("SymbolPredicate.Or(global::Nosfy.Engine.SymbolPredicate.Symbol(\"System.DateTime.Now\")", source);
        }

        [Fact]
        public async Task The_generated_analyzer_reports_each_rule_at_the_name()
        {
            var analyzer = BuildAnalyzer("samples/Minimal/Rules/Minimal.nosfy");
            const string code =
                "using System;\n" +
                "class C\n" +
                "{\n" +
                "    void M() => Console.WriteLine(DateTime.UtcNow);\n" +
                "}\n";

            var diagnostics = await Analyze(analyzer, code);

            Assert.Equal(
                new[]
                {
                    "MIN002 (4,17) C.M() uses System.Console; write through ILogger instead",
                    "MIN001 (4,44) System.DateTime.UtcNow reads the system clock; inject a TimeProvider instead",
                },
                diagnostics.Select(d =>
                {
                    var start = d.Location.GetLineSpan().StartLinePosition;
                    return $"{d.Id} ({start.Line + 1},{start.Character + 1}) {d.GetMessage()}";
                }));
        }

        [Fact]
        public async Task The_minimal_samples_examples_pass()
        {
            var analyzer = BuildAnalyzer("samples/Minimal/Rules/Minimal.nosfy");
            var runner = new ExampleRunner.ExampleRunner(ImmutableArray.Create(analyzer));

            var result = await runner.RunFileAsync("Minimal.nosfy", Repository.Read("samples/Minimal/Rules/Minimal.nosfy"));

            Assert.Empty(result.Failures.Select(f => f.ToString()));
            Assert.Equal(11, result.Passed);
        }

        [Fact]
        public async Task A_nonexample_that_violates_the_rule_fails()
        {
            var analyzer = BuildAnalyzer("samples/Minimal/Rules/Minimal.nosfy");
            var runner = new ExampleRunner.ExampleRunner(ImmutableArray.Create(analyzer));
            var text = Repository.Read("samples/Minimal/Rules/Minimal.nosfy")
                .Replace("=> time.GetUtcNow();", "=> System.DateTime.Now;");

            var result = await runner.RunFileAsync("Minimal.nosfy", text);

            var failure = Assert.Single(result.Failures).ToString();
            Assert.Contains("error NOSFY010: MIN001 nonexample \"TimeProvider is the replacement\": expected no MIN001", failure);
        }

        [Fact]
        public async Task The_generated_analyzer_combines_and_or_and_not()
        {
            const string rules =
                "namespace Contoso.Time\n" +
                "rule TIME1 \"Read UTC time\"\n" +
                "    message \"{target} is local time\"\n" +
                "    forbid System.DateTime.Now or System.DateTime.UtcNow or System.DateTime.Today\n" +
                "        neither\n" +
                "            System.DateTime.UtcNow\n";
            var analyzer = BuildAnalyzerFromText("Time.nosfy", rules);
            const string code =
                "using System;\n" +
                "class C\n" +
                "{\n" +
                "    DateTime A() => DateTime.Now;\n" +
                "    DateTime B() => DateTime.UtcNow;\n" +
                "    DateTime D() => DateTime.Today;\n" +
                "}\n";

            var diagnostics = await Analyze(analyzer, code);

            Assert.Equal(
                new[] { "TIME1 (4,30) System.DateTime.Now is local time", "TIME1 (6,30) System.DateTime.Today is local time" },
                diagnostics.Select(d =>
                {
                    var start = d.Location.GetLineSpan().StartLinePosition;
                    return $"{d.Id} ({start.Line + 1},{start.Character + 1}) {d.GetMessage()}";
                }));
        }

        [Fact]
        public void Compiles_the_architecture_sample_without_diagnostics()
        {
            var (generated, diagnostics) = Generate("samples/Architecture.nosfy");

            Assert.Empty(diagnostics.Select(d => d.ToString()));
            var source = Assert.Single(generated);
            Assert.Contains("new global::Nosfy.Engine.SequenceFix(new global::Nosfy.Engine.AddAttributeTemplateFix(", source);
        }

        [Fact]
        public void Reports_unknown_message_placeholders()
        {
            var text = "namespace Contoso.Bad\nrule BAD1 \"Title\"\n    message \"{nope} used\"\n    forbid System.Console\n";

            var result = NosfyGenerator.Compile("Test.nosfy", text);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal("NOSFY003", diagnostic.Descriptor.Id);
            Assert.Null(result.RuleSet);
        }

        [Fact]
        public void Lowers_neither_and_type_keywords()
        {
            var text =
                "namespace Contoso.Names\n" +
                "rule NAME1 \"Title\"\n" +
                "    forbid System.Console or bool\n" +
                "        neither\n" +
                "            System.Console.Out\n" +
                "            System.Console.Error\n";

            var result = NosfyGenerator.Compile("Test.nosfy", text);

            Assert.Empty(result.Diagnostics.Select(d => d.Message));
            var effect = Assert.IsType<Binding.BoundForbidUse>(Assert.Single(Assert.Single(result.RuleSet!.Rules).Cases).Effect.Value);
            var and = Assert.IsType<Binding.BoundAndPredicate>(effect.Target.Value);
            Assert.IsType<Binding.BoundOrPredicate>(and.Operands[0].Value);
            var not = Assert.IsType<Binding.BoundNotPredicate>(and.Operands[1].Value);
            Assert.IsType<Binding.BoundOrPredicate>(not.Operand.Value);
        }

        [Fact]
        public void A_file_without_a_namespace_line_takes_the_root_namespace()
        {
            var (sources, diagnostics) = GenerateText("Time.nosfy", "rule TIME1 \"Title\"\n    forbid System.DateTime.Now\n", rootNamespace: "Contoso.Rules");

            Assert.Empty(diagnostics);
            Assert.Contains("namespace Contoso.Rules", Assert.Single(sources));
            Assert.Contains("public sealed partial class Time :", sources[0]);
        }

        [Fact]
        public void A_version_line_needs_no_namespace()
        {
            var result = NosfyGenerator.Compile("Time.nosfy", "version 1\nrule TIME1 \"Title\"\n    forbid System.DateTime.Now\n", rootNamespace: "Contoso.Rules");

            Assert.Empty(result.Diagnostics);
            Assert.Equal("Contoso.Rules", result.RuleSet!.Namespace);
        }

        [Theory]
        [InlineData(null, "A rules file without a 'namespace' line takes its project's RootNamespace, and the project has none")]
        [InlineData("My-Rules", "A rules file without a 'namespace' line takes its project's RootNamespace, and 'My-Rules' isn't a namespace")]
        public void Reports_a_file_without_a_namespace(string? rootNamespace, string message)
        {
            var result = NosfyGenerator.Compile("Time.nosfy", "\nrule TIME1 \"Title\"\n    forbid System.DateTime.Now\n", rootNamespace: rootNamespace);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal("NOSFY003", diagnostic.Descriptor.Id);
            Assert.StartsWith(message, diagnostic.Message);
            Assert.Equal(new TextSpan(1, 0), diagnostic.Span);
            Assert.Null(result.RuleSet);
        }

        [Theory]
        [InlineData("    forbid Unknown\n", "NOSFY003", "No selector is named 'Unknown'")]
        [InlineData("    require modifier sealed\n", "NOSFY003", "A 'require' needs a condition that says which declarations")]
        [InlineData("    require modifier sealed\n        namespace\n", "NOSFY003", "This rule's declarations are namespaces")]
        [InlineData("    restrict System.Console\n", "NOSFY003", "A 'restrict' needs 'to'")]
        [InlineData("    forbid System.Collections.Generic.List<int>\n", "NOSFY002", "A closed generic type reference is not supported")]
        [InlineData("    case\n        forbid System.Console\n    case \"files\"\n        message \"{nope}\"\n        forbid System.IO.File\n", "NOSFY003", "Unknown placeholder '{nope}'")]
        public void Reports_conditions_it_cannot_bind(string body, string id, string message)
        {
            var result = NosfyGenerator.Compile("Test.nosfy", "namespace Contoso.Bad\nrule BAD1 \"Title\"\n" + body);

            Assert.Contains(result.Diagnostics, d => d.Descriptor.Id == id && d.Message.StartsWith(message));
            Assert.Null(result.RuleSet);
        }

        private static (ImmutableArray<string> Sources, ImmutableArray<Diagnostic> Diagnostics) Generate(string rulesPath) =>
            GenerateText(Repository.Path(rulesPath), Repository.Read(rulesPath), ProjectCode(rulesPath));

        /// <summary>
        /// Runs the generator as a rules project would: over the rules file, in a compilation with the
        /// project's own <paramref name="code"/>, where `custom` methods live, and the engine it uses.
        /// </summary>
        /// <param name="rootNamespace">The project's RootNamespace, as build/Nosfy.targets passes it to the generator.</param>
        internal static (ImmutableArray<string> Sources, ImmutableArray<Diagnostic> Diagnostics) GenerateText(string path, string text, IReadOnlyList<string>? code = null, string? rootNamespace = null)
        {
            var driver = CSharpGeneratorDriver.Create(
                new[] { new NosfyGenerator().AsSourceGenerator() },
                ImmutableArray.Create<AdditionalText>(new RulesText(path, text)),
                optionsProvider: new BuildProperties(rootNamespace));
            // Without code of its own, the project has nothing `custom` could call; leaving the engine out
            // keeps the many generator runs in these tests fast.
            var compilation = code == null
                ? CSharpCompilation.Create("Rules", references: PlatformReferences)
                : CSharpCompilation.Create("Rules", ProjectTrees(code), PlatformReferences.Concat(RoslynReferences));

            var result = driver.RunGenerators(compilation).GetRunResult();
            return (result.GeneratedTrees.Select(t => t.ToString()).ToImmutableArray(), result.Diagnostics);
        }

        /// <summary>Compiles the generated source with the engine, as build/Nosfy.targets does, and loads the analyzer.</summary>
        internal static DiagnosticAnalyzer BuildAnalyzer(string rulesPath) =>
            BuildAnalyzerFromText(Repository.Path(rulesPath), Repository.Read(rulesPath), ProjectCode(rulesPath));

        internal static DiagnosticAnalyzer BuildAnalyzerFromText(string path, string text, IReadOnlyList<string>? code = null, string? rootNamespace = null)
        {
            var (generated, diagnostics) = GenerateText(path, text, code, rootNamespace);
            // Warnings, such as NOSFY005, still generate an analyzer; the feature snapshots show them.
            Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

            var trees = ProjectTrees(code).Concat(generated.Select(s => CSharpSyntaxTree.ParseText(s))).ToList();
            var compilation = CSharpCompilation.Create(
                "RuleSet" + Guid.NewGuid().ToString("N"),
                trees,
                PlatformReferences.Concat(RoslynReferences),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));

            var assembly = Assembly.Load(stream.ToArray());
            var type = assembly.GetTypes().Single(t => typeof(DiagnosticAnalyzer).IsAssignableFrom(t) && !t.IsAbstract);
            return (DiagnosticAnalyzer)Activator.CreateInstance(type)!;
        }

        internal static Task<ImmutableArray<Diagnostic>> Analyze(DiagnosticAnalyzer analyzer, string code) =>
            Analyze(analyzer, ("", code));

        /// <summary>Analyzes a compilation of several documents, each with its file path.</summary>
        internal static async Task<ImmutableArray<Diagnostic>> Analyze(DiagnosticAnalyzer analyzer, params (string Path, string Code)[] documents) =>
            await AnalyzeAssembly(analyzer, "Consumer", documents);

        /// <summary>Analyzes a compilation of several documents, as the assembly <paramref name="assemblyName"/>.</summary>
        internal static async Task<ImmutableArray<Diagnostic>> AnalyzeAssembly(DiagnosticAnalyzer analyzer, string assemblyName, params (string Path, string Code)[] documents)
        {
            var compilation = CSharpCompilation.Create(
                assemblyName,
                documents.Select(d => CSharpSyntaxTree.ParseText(d.Code, path: d.Path)),
                PlatformReferences,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            var diagnostics = await compilation.WithAnalyzers(ImmutableArray.Create(analyzer)).GetAnalyzerDiagnosticsAsync();
            return diagnostics.OrderBy(d => d.Location.SourceTree?.FilePath).ThenBy(d => d.Location.SourceSpan.Start).ToImmutableArray();
        }

        /// <summary>The build properties the generator sees: only RootNamespace, when given.</summary>
        private sealed class BuildProperties : AnalyzerConfigOptionsProvider
        {
            private readonly Options _global;

            public BuildProperties(string? rootNamespace) =>
                _global = new Options(rootNamespace == null ? null : ("build_property.RootNamespace", rootNamespace));

            public override AnalyzerConfigOptions GlobalOptions => _global;

            public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Options.Empty;

            public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Options.Empty;

            private sealed class Options : AnalyzerConfigOptions
            {
                public static readonly Options Empty = new Options(null);

                private readonly (string Key, string Value)? _option;

                public Options((string Key, string Value)? option) => _option = option;

                public override bool TryGetValue(string key, out string value)
                {
                    value = _option is { } option && option.Key == key ? option.Value : null!;
                    return value != null;
                }
            }
        }

        private sealed class RulesText : AdditionalText
        {
            private readonly string _text;

            public RulesText(string path, string text)
            {
                Path = path;
                _text = text;
            }

            public override string Path { get; }

            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(_text);
        }
    }
}
