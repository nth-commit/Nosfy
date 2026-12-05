using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Rules.Compiler;
using Rules.Compiler.Binding;
using Rules.Compiler.Generation;

namespace Rules.Benchmarks
{
    internal static class Repository
    {
        /// <summary>The repository root: the nearest folder above the binaries holding global.json.</summary>
        public static string Root { get; } = FindRoot();

        public static string Path(string relative) => System.IO.Path.Combine(Root, relative);

        private static string FindRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(System.IO.Path.Combine(dir.FullName, "global.json")))
                {
                    return dir.FullName;
                }
            }

            throw new InvalidOperationException("Couldn't find the repository root (global.json).");
        }
    }

    internal static class References
    {
        /// <summary>The runtime's own assemblies.</summary>
        public static ImmutableArray<MetadataReference> Platform { get; } =
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(System.IO.Path.PathSeparator)
                .Where(p => System.IO.Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || System.IO.Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll")
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToImmutableArray();

        /// <summary>Roslyn, which the engine and a rule set's code compile against.</summary>
        public static ImmutableArray<MetadataReference> Roslyn { get; } =
            new[] { typeof(Compilation), typeof(CSharpCompilation), typeof(Workspace), typeof(System.Composition.ExportAttribute) }
                .Select(t => (MetadataReference)MetadataReference.CreateFromFile(t.Assembly.Location))
                .ToImmutableArray();

        public static ImmutableArray<MetadataReference> PlatformAndRoslyn { get; } = Platform.AddRange(Roslyn);

        public static CSharpParseOptions ParseOptions { get; } = new CSharpParseOptions(LanguageVersion.Preview);
    }

    /// <summary>
    /// A rules project: one of the samples' rules files, the C# beside it, and the engine sources
    /// that build/Rules.targets compiles into every rule set.
    /// </summary>
    internal sealed class RuleSetProject
    {
        private static readonly Dictionary<string, string> Files = new Dictionary<string, string>
        {
            ["Minimal"] = "samples/Minimal/Rules/Minimal.rules",
            ["Architecture"] = "samples/Architecture.rules",
            ["Style"] = "samples/Style.rules",
        };

        private static readonly ConcurrentDictionary<string, RuleSetProject> Cache = new ConcurrentDictionary<string, RuleSetProject>();

        private static readonly Lazy<ImmutableArray<SyntaxTree>> EngineTrees = new Lazy<ImmutableArray<SyntaxTree>>(() =>
            Directory.GetFiles(Repository.Path("src/Rules.Engine"), "*.cs", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), References.ParseOptions, path: p))
                .ToImmutableArray());

        private RuleSetProject(string name, string path, string text, CSharpCompilation compilation)
        {
            Name = name;
            Path = path;
            Text = text;
            Compilation = compilation;
            Customs = CustomMethods.From(compilation, default);
        }

        public static IEnumerable<string> Names => Files.Keys;

        public string Name { get; }

        public string Path { get; }

        public string Text { get; }

        /// <summary>The generated analyzer's class name, from the file name.</summary>
        public string ClassName => System.IO.Path.GetFileNameWithoutExtension(Path);

        /// <summary>The rules project's compilation, before the generator adds to it.</summary>
        public CSharpCompilation Compilation { get; }

        /// <summary>The methods `custom` may call, read from <see cref="Compilation"/>.</summary>
        public CustomMethods Customs { get; }

        public static RuleSetProject Load(string name) => Cache.GetOrAdd(name, n =>
        {
            var path = Repository.Path(Files[n]);
            var code = Directory.GetFiles(System.IO.Path.GetDirectoryName(path)!, "*.cs", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), References.ParseOptions, path: p));
            var compilation = CSharpCompilation.Create(
                "Rules",
                EngineTrees.Value.AddRange(code),
                References.PlatformAndRoslyn,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            return new RuleSetProject(n, path, File.ReadAllText(path), compilation);
        });

        /// <summary>Compiles the rules file, then builds and loads its analyzer as build/Rules.targets would.</summary>
        public DiagnosticAnalyzer BuildAnalyzer()
        {
            var result = RulesGenerator.Compile(Path, Text, Customs);
            if (result.RuleSet == null)
            {
                throw new InvalidOperationException($"{Name} has errors:\n" + string.Join("\n", result.Diagnostics.Select(d => d.Message)));
            }

            var compilation = Compilation
                .WithAssemblyName("RuleSet" + Guid.NewGuid().ToString("N"))
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Emitter.Emit(result.RuleSet), References.ParseOptions, path: ClassName + ".g.cs"));

            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            if (!emit.Success)
            {
                throw new InvalidOperationException($"{Name}'s analyzer doesn't build:\n" + string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
            }

            var type = Assembly.Load(stream.ToArray()).GetTypes().Single(t => typeof(DiagnosticAnalyzer).IsAssignableFrom(t) && !t.IsAbstract);
            return (DiagnosticAnalyzer)Activator.CreateInstance(type)!;
        }
    }

    /// <summary>
    /// C# code to run the generated analyzers over: one project's sources, in one compilation against
    /// the runtime's assemblies and Roslyn, with the preprocessor symbols its target framework defines.
    /// Corpora outside this repository are git submodules under benchmarks/corpora; one whose
    /// submodule isn't checked out is left out. References a corpus doesn't have leave compile
    /// errors; the report command counts them.
    /// </summary>
    internal sealed class Corpus
    {
        /// <summary>The symbols the SDK defines for net10.0.</summary>
        private static readonly string[] Net10 =
            new[] { "NET", "NETCOREAPP", "NET10_0" }
                .Concat(Enumerable.Range(5, 6).Select(v => $"NET{v}_0_OR_GREATER"))
                .Concat(new[] { "NETCOREAPP1_0", "NETCOREAPP1_1", "NETCOREAPP2_0", "NETCOREAPP2_1", "NETCOREAPP2_2", "NETCOREAPP3_0", "NETCOREAPP3_1" }.Select(v => v + "_OR_GREATER"))
                .ToArray();

        /// <summary>Each corpus: its name, its project folder, and its preprocessor symbols.</summary>
        private static readonly (string Name, string Folder, string[] Symbols)[] Definitions =
        {
            ("Engine", "src/Rules.Engine", new[] { "NETSTANDARD", "NETSTANDARD2_0" }),
            // Dapper 2.1.100, the library itself, as its net10.0 build compiles it.
            ("Dapper", "benchmarks/corpora/Dapper/Dapper", Net10),
        };

        private static readonly ConcurrentDictionary<string, Corpus> Cache = new ConcurrentDictionary<string, Corpus>();

        private Corpus(string name, CSharpCompilation compilation, int lines)
        {
            Name = name;
            Compilation = compilation;
            Lines = lines;
        }

        public string Name { get; }

        public CSharpCompilation Compilation { get; }

        public int Files => Compilation.SyntaxTrees.Count();

        public int Lines { get; }

        public static IEnumerable<string> Names =>
            Definitions.Where(d => Directory.Exists(Repository.Path(d.Folder)) && SourceFiles(Repository.Path(d.Folder)).Any()).Select(d => d.Name);

        public static Corpus Load(string name) => Cache.GetOrAdd(name, n =>
        {
            var definition = Definitions.Single(d => d.Name == n);
            var options = References.ParseOptions.WithPreprocessorSymbols(definition.Symbols);
            var texts = SourceFiles(Repository.Path(definition.Folder)).OrderBy(p => p, StringComparer.Ordinal).Select(p => (Path: p, Text: File.ReadAllText(p))).ToList();
            var trees = texts.Select(t => CSharpSyntaxTree.ParseText(t.Text, options, path: t.Path));
            var compilation = CSharpCompilation.Create(
                n,
                trees,
                References.PlatformAndRoslyn,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
            return new Corpus(n, compilation, texts.Sum(t => t.Text.Count(c => c == '\n')));
        });

        private static IEnumerable<string> SourceFiles(string dir) =>
            Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
                .Where(p => !System.IO.Path.GetRelativePath(dir, p)
                    .Split(System.IO.Path.DirectorySeparatorChar)
                    .SkipLast(1)
                    .Any(part => part is "bin" or "obj"));
    }
}
