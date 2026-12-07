using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler;
using Nosfy.Compiler.Binding;
using Nosfy.Compiler.Generation;

namespace Nosfy.LanguageServer
{
    /// <summary>
    /// Builds a rules file's analyzer in memory, as build/Nosfy.targets builds a rule-set project:
    /// the rules compiler's C# compiled with the engine's sources and the project's own C# into
    /// one assembly. The engine's sources are resources of this assembly.
    /// </summary>
    internal static class RuleSetBuild
    {
        /// <summary>
        /// The target the analyzer compiles for: the runtime's own, since it loads here. Roslyn's
        /// assemblies, built for net9.0, compile against it.
        /// </summary>
        private const string Target = "net10.0";

        private const string EngineResources = "Nosfy.Engine/";

        private static readonly Lazy<ImmutableArray<SyntaxTree>> EngineTrees = new(() =>
        {
            var assembly = typeof(RuleSetBuild).Assembly;
            return assembly.GetManifestResourceNames()
                .Where(name => name.StartsWith(EngineResources, StringComparison.Ordinal))
                .OrderBy(name => name, StringComparer.Ordinal)
                .Select(name =>
                {
                    using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
                    return CSharpSyntaxTree.ParseText(reader.ReadToEnd(), path: name);
                })
                .ToImmutableArray();
        });

        /// <summary>
        /// The platform's reference assemblies, then Roslyn's. Roslyn's come from the assemblies
        /// loaded here, read in memory, since in a browser an assembly has no file. The playground
        /// keeps them whole (see Nosfy.Playground.csproj).
        /// </summary>
        private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
            ExampleRunner.ReferenceAssemblies.For(Target).AddRange(
                new[] { typeof(Compilation), typeof(CSharpCompilation), typeof(Microsoft.CodeAnalysis.Workspace), typeof(System.Composition.ExportAttribute) }
                    .Select(t => t.Assembly)
                    .Distinct()
                    .Select(InMemory)));

        /// <summary>The analyzer, or why there is none: a heading and the problems under it, each on a line.</summary>
        public sealed record Result(DiagnosticAnalyzer? Analyzer, string Heading, ImmutableArray<string> Problems);

        /// <summary>What a build takes: the rules file, the rules project's C# files and its RootNamespace.</summary>
        public sealed record Input(string Path, string Text, ImmutableArray<CSharpFile> CSharp, string? RootNamespace)
        {
            public bool Equals(Input? other) =>
                other is not null && Path == other.Path && Text == other.Text && RootNamespace == other.RootNamespace && CSharp.SequenceEqual(other.CSharp);

            public override int GetHashCode() => HashCode.Combine(Path, Text, RootNamespace, CSharp.Length);
        }

        /// <summary>A C# file of the rules project: its path and text.</summary>
        public sealed record CSharpFile(string Path, string Text);

        private static readonly object LastLock = new();
        private static (Input Input, Result Result)? _last;

        /// <summary>
        /// Builds the analyzer of a rules file. A `custom` condition or fix calls a method of the
        /// rules project, in its C# files, so a file with one builds only with the files that
        /// define it. Each build loads an assembly, which stays loaded, so a run of the same input
        /// again takes the last build's result.
        /// </summary>
        public static Result Build(Input input, CancellationToken cancellationToken)
        {
            lock (LastLock)
            {
                if (_last is { } last && last.Input.Equals(input))
                {
                    return last.Result;
                }
            }

            var result = BuildNew(input, cancellationToken);
            lock (LastLock)
            {
                _last = (input, result);
            }

            return result;
        }

        private static Result BuildNew(Input input, CancellationToken cancellationToken)
        {
            var (path, text, files, rootNamespace) = input;
            var source = SourceText.From(text);
            ImmutableArray<string> Lines(CompileResult compiled) => compiled.Diagnostics
                .Where(d => d.IsError)
                .Select(d => $"Line {source.Lines.GetLinePosition(d.Span.Start).Line + 1}: {d.Descriptor.Id}: {d.Message}")
                .ToImmutableArray();

            // As the editor compiles it: the file's own problems, without its `custom` methods.
            var read = NosfyGenerator.Compile(path, text, rootNamespace: rootNamespace);
            if (read.HasErrors)
            {
                return new Result(null, "The rules file has problems, so it can't run.", Lines(read));
            }

            // The project's methods, as the generator finds them in the project's compilation.
            var trees = files.Select(f => CSharpSyntaxTree.ParseText(f.Text, path: f.Path, cancellationToken: cancellationToken)).ToImmutableArray();
            var project = CSharpCompilation.Create("RulesProject", EngineTrees.Value.AddRange(trees), References.Value);
            var compiled = NosfyGenerator.Compile(path, text, CustomMethods.From(project, cancellationToken), rootNamespace);
            if (compiled.RuleSet is not { } ruleSet)
            {
                return new Result(
                    null,
                    files.IsEmpty
                        ? "The file calls `custom` methods, which a rules project defines in C#, and the run has no C# files, so it can't run."
                        : $"The file's `custom` methods don't match its C# files ({string.Join(", ", files.Select(f => System.IO.Path.GetFileName(f.Path)))}), so it can't run.",
                    Lines(compiled));
            }

            var generated = CSharpSyntaxTree.ParseText(Emitter.Emit(ruleSet), path: $"{ruleSet.Namespace}.{ruleSet.ClassName}.g.cs", cancellationToken: cancellationToken);
            var compilation = CSharpCompilation.Create(
                "RuleSet" + Guid.NewGuid().ToString("N"),
                EngineTrees.Value.AddRange(trees).Add(generated),
                References.Value,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream, cancellationToken: cancellationToken);
            if (!emit.Success)
            {
                return new Result(
                    null,
                    "The rule set's C# doesn't compile, so it can't run.",
                    emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(Line).ToImmutableArray());
            }

            var assembly = Assembly.Load(stream.ToArray());
            var type = assembly.GetTypes().Single(t => typeof(DiagnosticAnalyzer).IsAssignableFrom(t) && !t.IsAbstract);
            return new Result((DiagnosticAnalyzer)Activator.CreateInstance(type)!, "", ImmutableArray<string>.Empty);
        }

        /// <summary>An error, with its file and line when it is in one of the project's files.</summary>
        private static string Line(Diagnostic diagnostic)
        {
            var span = diagnostic.Location.GetLineSpan();
            var where = span.IsValid && !span.Path.StartsWith(EngineResources, StringComparison.Ordinal) && !span.Path.EndsWith(".g.cs", StringComparison.Ordinal)
                ? $"{System.IO.Path.GetFileName(span.Path)} line {span.StartLinePosition.Line + 1}: "
                : "";
            return $"{where}{diagnostic.Id}: {diagnostic.GetMessage()}";
        }

        /// <summary>A loaded assembly's metadata, which stays in memory while the assembly is loaded: for the process.</summary>
        private static unsafe MetadataReference InMemory(Assembly assembly)
        {
            if (!assembly.TryGetRawMetadata(out var blob, out var length))
            {
                throw new InvalidOperationException($"This runtime can't read the metadata of {assembly.GetName().Name}.");
            }

            return AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((IntPtr)blob, length)).GetReference(display: assembly.GetName().Name);
        }
    }
}
