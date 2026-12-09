using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nosfy.ExampleRunner
{
    /// <summary>
    /// Usage: Nosfy.ExampleRunner --analyzer &lt;rule-set.dll&gt; [--root-namespace &lt;namespace&gt;] [--packages &lt;folder&gt;] &lt;file.nosfy&gt;...
    ///
    /// --root-namespace is the rules project's RootNamespace, which a file without a `namespace` line takes.
    /// --packages is the folder where the files' `package` items are restored and remembered (see <see cref="PackageRestore"/>).
    /// Checks each rules file against the analyzer built from it (see <see cref="ExampleRunner"/>).
    /// Problems print in MSBuild's canonical error format, located in the rules file.
    /// </summary>
    public static class Program
    {
        private const string Usage = "usage: Nosfy.ExampleRunner --analyzer <rule-set.dll> [--root-namespace <namespace>] [--packages <folder>] <file.nosfy>...";

        public static async Task<int> Main(string[] args)
        {
            string? analyzer = null;
            string? rootNamespace = null;
            string? packages = null;
            var files = new List<string>();
            for (var i = 0; i < args.Length; i++)
            {
                var option = args[i] is "--analyzer" or "--root-namespace" or "--packages";
                if (option && i + 1 >= args.Length)
                {
                    Console.Error.WriteLine(Usage);
                    return 2;
                }

                switch (args[i])
                {
                    case "--analyzer":
                        analyzer = args[++i];
                        break;
                    case "--root-namespace":
                        rootNamespace = string.IsNullOrWhiteSpace(args[++i]) ? null : args[i].Trim();
                        break;
                    case "--packages":
                        packages = string.IsNullOrWhiteSpace(args[++i]) ? null : args[i].Trim();
                        break;
                    default:
                        files.Add(args[i]);
                        break;
                }
            }

            if (analyzer == null || files.Count == 0)
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }

            analyzer = Path.GetFullPath(analyzer);
            var loaded = LoadAnalyzers(analyzer);
            if (loaded.Error != null)
            {
                Console.WriteLine($"{analyzer}: error NOSFY013: {loaded.Error}");
                return 1;
            }

            var restore = new PackageRestore(packages ?? PackageRestore.DefaultCacheDirectory);
            var runner = new ExampleRunner(loaded.Analyzers, rootNamespace, restore);
            var failures = 0;
            var passed = 0;
            var results = await runner.RunFilesAsync(files.Select(f => (Path.GetFullPath(f), File.ReadAllText(f))).ToList());
            foreach (var result in results)
            {
                passed += result.Passed;
                foreach (var failure in result.Failures)
                {
                    Console.WriteLine(failure);
                    failures += failure.IsWarning ? 0 : 1;
                }
            }

            Console.WriteLine($"Rule examples: {passed} passed, {failures} failed.");
            return failures == 0 ? 0 : 1;
        }

        /// <summary>
        /// The analyzers in the assembly at <paramref name="path"/>, or why they couldn't load. An
        /// assembly built against a newer Roslyn than the runner's can't load in this process.
        /// </summary>
        private static (ImmutableArray<DiagnosticAnalyzer> Analyzers, string? Error) LoadAnalyzers(string path)
        {
            var roslyn = typeof(Compilation).Assembly.GetName().Version!;
            if (NewerRoslyn(path, roslyn) is { } newer)
            {
                return (default, $"The analyzer references {newer.Name} {newer.Version}, a newer Roslyn than the example runner's {roslyn}. " +
                    $"Reference Microsoft.CodeAnalysis.CSharp and Microsoft.CodeAnalysis.CSharp.Workspaces at {roslyn.ToString(3)} or older, or set RunRuleExamples to false.");
            }

            Type[] types;
            try
            {
                types = Assembly.LoadFrom(path).GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                var reasons = e.LoaderExceptions.OfType<Exception>().Select(l => l.Message).Distinct();
                return (default, "The example runner couldn't load the analyzer's types: " + string.Join(" ", reasons));
            }
            catch (Exception e) when (e is FileLoadException or FileNotFoundException or BadImageFormatException)
            {
                return (default, "The example runner couldn't load the analyzer: " + e.Message);
            }

            var analyzers = types
                .Where(t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t))
                .Where(t => t.GetCustomAttribute<DiagnosticAnalyzerAttribute>() != null)
                .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
                .ToImmutableArray();
            return (analyzers, null);
        }

        /// <summary>A Roslyn assembly that <paramref name="path"/> references at a version above <paramref name="roslyn"/>.</summary>
        private static AssemblyName? NewerRoslyn(string path, Version roslyn)
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
            {
                return null;
            }

            var metadata = pe.GetMetadataReader();
            foreach (var handle in metadata.AssemblyReferences)
            {
                var reference = metadata.GetAssemblyReference(handle).GetAssemblyName();
                if (reference.Name is { } name
                    && (name == "Microsoft.CodeAnalysis" || name.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal))
                    && reference.Version > roslyn)
                {
                    return reference;
                }
            }

            return null;
        }
    }
}
