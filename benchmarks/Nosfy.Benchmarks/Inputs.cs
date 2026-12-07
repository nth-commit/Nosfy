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
using Nosfy.Compiler;
using Nosfy.Compiler.Binding;
using Nosfy.Compiler.Generation;

namespace Nosfy.Benchmarks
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
    /// A rules project: a rules file, the C# beside it, and the engine sources that the
    /// generator adds to every rule set. The rules files are the samples' and
    /// Banned/Banned.nosfy, which <see cref="BannedApiBenchmarks"/> compares with BannedApiAnalyzers.
    /// </summary>
    internal sealed class RuleSetProject
    {
        public const string Banned = "Banned";

        private static readonly Dictionary<string, string> Files = new Dictionary<string, string>
        {
            ["Minimal"] = "samples/Minimal/Rules/Minimal.nosfy",
            ["Architecture"] = "samples/Architecture.nosfy",
            ["Style"] = "samples/Style.nosfy",
            [Banned] = "benchmarks/Nosfy.Benchmarks/Banned/Banned.nosfy",
        };

        private static readonly ConcurrentDictionary<string, RuleSetProject> Cache = new ConcurrentDictionary<string, RuleSetProject>();

        /// <summary>The engine's source, as the generator adds it to a rules project.</summary>
        private static readonly Lazy<ImmutableArray<SyntaxTree>> EngineTrees = new Lazy<ImmutableArray<SyntaxTree>>(() =>
            EngineSource.Files
                .Select(file => CSharpSyntaxTree.ParseText(file.Text, References.ParseOptions, path: file.HintName))
                .ToImmutableArray());

        private RuleSetProject(string name, string path, string text, CSharpCompilation compilation)
        {
            Name = name;
            Path = path;
            Text = text;
            Compilation = compilation;
            Customs = CustomMethods.From(compilation, default);
        }

        /// <summary>The samples' rule sets.</summary>
        public static IEnumerable<string> Names => Files.Keys.Where(n => n != Banned);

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
                code,
                References.PlatformAndRoslyn,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            return new RuleSetProject(n, path, File.ReadAllText(path), compilation);
        });

        /// <summary>Compiles the rules file, then builds and loads its analyzer, with the engine, as a rules project's build would.</summary>
        public DiagnosticAnalyzer BuildAnalyzer()
        {
            var result = NosfyGenerator.Compile(Path, Text, Customs);
            if (result.RuleSet == null)
            {
                throw new InvalidOperationException($"{Name} has errors:\n" + string.Join("\n", result.Diagnostics.Select(d => d.Message)));
            }

            var compilation = Compilation
                .WithAssemblyName("RuleSet" + Guid.NewGuid().ToString("N"))
                .AddSyntaxTrees(EngineTrees.Value)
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
    /// errors; the report command counts them. A corpus whose project has global usings gets them
    /// in one more file, which <see cref="Lines"/> doesn't count.
    /// </summary>
    internal sealed class Corpus
    {
        /// <summary>The symbols the SDK defines for net10.0.</summary>
        private static readonly string[] Net10 = Net(10);

        /// <summary>
        /// The symbols Newtonsoft.Json's project defines for net8.0, in its order without its
        /// duplicate.
        /// </summary>
        private static readonly string[] NewtonsoftJsonNet8 =
        {
            "HAVE_APPCONTEXT",
            "HAVE_ADO_NET",
            "HAVE_APP_DOMAIN",
            "HAVE_ASYNC",
            "HAVE_ASYNC_DISPOSABLE",
            "HAVE_BIG_INTEGER",
            "HAVE_BINARY_FORMATTER",
            "HAVE_BINARY_SERIALIZATION",
            "HAVE_BINARY_EXCEPTION_SERIALIZATION",
            "HAVE_CHAR_TO_LOWER_WITH_CULTURE",
            "HAVE_CHAR_TO_STRING_WITH_CULTURE",
            "HAVE_COM_ATTRIBUTES",
            "HAVE_COMPONENT_MODEL",
            "HAVE_CONCURRENT_COLLECTIONS",
            "HAVE_COVARIANT_GENERICS",
            "HAVE_DATA_CONTRACTS",
            "HAVE_DATE_TIME_OFFSET",
            "HAVE_DB_NULL_TYPE_CODE",
            "HAVE_DYNAMIC",
            "HAVE_EMPTY_TYPES",
            "HAVE_ENTITY_FRAMEWORK",
            "HAVE_EXPRESSIONS",
            "HAVE_FAST_REVERSE",
            "HAVE_FSHARP_TYPES",
            "HAVE_FULL_REFLECTION",
            "HAVE_GUID_TRY_PARSE",
            "HAVE_HASH_SET",
            "HAVE_ICLONEABLE",
            "HAVE_ICONVERTIBLE",
            "HAVE_IGNORE_DATA_MEMBER_ATTRIBUTE",
            "HAVE_INOTIFY_COLLECTION_CHANGED",
            "HAVE_INOTIFY_PROPERTY_CHANGING",
            "HAVE_ISET",
            "HAVE_LINQ",
            "HAVE_MEMORY_BARRIER",
            "HAVE_METHOD_IMPL_ATTRIBUTE",
            "HAVE_NON_SERIALIZED_ATTRIBUTE",
            "HAVE_READ_ONLY_COLLECTIONS",
            "HAVE_REFLECTION_EMIT",
            "HAVE_REGEX_TIMEOUTS",
            "HAVE_SECURITY_SAFE_CRITICAL_ATTRIBUTE",
            "HAVE_SERIALIZATION_BINDER_BIND_TO_NAME",
            "HAVE_STREAM_READER_WRITER_CLOSE",
            "HAVE_STRING_JOIN_WITH_ENUMERABLE",
            "HAVE_TIME_SPAN_PARSE_WITH_CULTURE",
            "HAVE_TIME_SPAN_TO_STRING_WITH_CULTURE",
            "HAVE_TIME_ZONE_INFO",
            "HAVE_TRACE_WRITER",
            "HAVE_TYPE_DESCRIPTOR",
            "HAVE_UNICODE_SURROGATE_DETECTION",
            "HAVE_VARIANT_TYPE_PARAMETERS",
            "HAVE_VERSION_TRY_PARSE",
            "HAVE_XLINQ",
            "HAVE_XML_DOCUMENT",
            "HAVE_XML_DOCUMENT_TYPE",
            "HAVE_CONCURRENT_DICTIONARY",
            "HAVE_INDEXOF_STRING_COMPARISON",
            "HAVE_REPLACE_STRING_COMPARISON",
            "HAVE_GETHASHCODE_STRING_COMPARISON",
            "HAVE_NULLABLE_ATTRIBUTES",
            "HAVE_DYNAMIC_CODE_COMPILED",
            "HAS_ARRAY_EMPTY",
            "HAVE_DATE_ONLY",
        };

        /// <summary>The global usings the SDK adds to a library with implicit usings.</summary>
        private static readonly string[] ImplicitUsings =
            { "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks" };

        /// <summary>Each corpus: its name, its project folder, its preprocessor symbols and its global usings.</summary>
        private static readonly (string Name, string Folder, string[] Symbols, string[] Usings)[] Definitions =
        {
            ("Engine", "src/Nosfy.Engine", new[] { "NETSTANDARD", "NETSTANDARD2_0" }, Array.Empty<string>()),
            // Dapper 2.1.100, the library itself, as its net10.0 build compiles it.
            ("Dapper", "benchmarks/corpora/Dapper/Dapper", Net10, Array.Empty<string>()),
            // Polly 8.9.1's Polly.Core, as its net10.0 build compiles it. Its build removes
            // System.Net.Http from the implicit usings and adds the others.
            ("Polly", "benchmarks/corpora/Polly/src/Polly.Core", Net10,
                ImplicitUsings.Where(u => u != "System.Net.Http")
                    .Concat(new[] { "System.Collections", "System.Collections.Concurrent", "System.Diagnostics", "System.Reflection", "Polly.Utils" })
                    .ToArray()),
            // Newtonsoft.Json 13.0.4, as its net8.0 build compiles it.
            ("Newtonsoft.Json", "benchmarks/corpora/Newtonsoft.Json/Src/Newtonsoft.Json", Net(8).Concat(NewtonsoftJsonNet8).ToArray(), Array.Empty<string>()),
        };

        /// <summary>The symbols the SDK defines for net{version}.0, from net5.0 on.</summary>
        private static string[] Net(int version) =>
            new[] { "NET", "NETCOREAPP", $"NET{version}_0" }
                .Concat(Enumerable.Range(5, version - 4).Select(v => $"NET{v}_0_OR_GREATER"))
                .Concat(new[] { "NETCOREAPP1_0", "NETCOREAPP1_1", "NETCOREAPP2_0", "NETCOREAPP2_1", "NETCOREAPP2_2", "NETCOREAPP3_0", "NETCOREAPP3_1" }.Select(v => v + "_OR_GREATER"))
                .ToArray();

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
            var trees = texts.Select(t => CSharpSyntaxTree.ParseText(t.Text, options, path: t.Path)).ToList();
            if (definition.Usings.Length > 0)
            {
                var usings = string.Concat(definition.Usings.Select(u => $"global using global::{u};\n"));
                trees.Add(CSharpSyntaxTree.ParseText(usings, options, path: System.IO.Path.Combine(Repository.Path(definition.Folder), "obj", "GlobalUsings.g.cs")));
            }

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
