using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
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

            var restore = new PackageRestore(packages ?? PackageRestore.DefaultCacheDirectory);
            var runner = new ExampleRunner(LoadAnalyzers(Path.GetFullPath(analyzer)), rootNamespace, restore);
            var failures = 0;
            var passed = 0;
            var results = await runner.RunFilesAsync(files.Select(f => (Path.GetFullPath(f), File.ReadAllText(f))).ToList());
            foreach (var result in results)
            {
                passed += result.Passed;
                foreach (var failure in result.Failures)
                {
                    Console.WriteLine(failure);
                    failures++;
                }
            }

            Console.WriteLine($"Rule examples: {passed} passed, {failures} failed.");
            return failures == 0 ? 0 : 1;
        }

        private static ImmutableArray<DiagnosticAnalyzer> LoadAnalyzers(string path)
        {
            var assembly = Assembly.LoadFrom(path);
            return assembly.GetTypes()
                .Where(t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t))
                .Where(t => t.GetCustomAttribute<DiagnosticAnalyzerAttribute>() != null)
                .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
                .ToImmutableArray();
        }
    }
}
