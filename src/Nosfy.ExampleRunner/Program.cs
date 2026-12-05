using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nosfy.ExampleRunner
{
    /// <summary>
    /// Usage: Nosfy.ExampleRunner --analyzer &lt;rule-set.dll&gt; [--root-namespace &lt;namespace&gt;] &lt;file.nosfy&gt;...
    ///
    /// --root-namespace is the rules project's RootNamespace, which a file without a `namespace` line takes.
    /// Checks each rules file against the analyzer built from it (see <see cref="ExampleRunner"/>).
    /// Problems print in MSBuild's canonical error format, located in the rules file.
    /// </summary>
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            var files = args.Skip(2).ToList();
            string? rootNamespace = null;
            if (files.Count >= 2 && files[0] == "--root-namespace")
            {
                rootNamespace = string.IsNullOrWhiteSpace(files[1]) ? null : files[1].Trim();
                files.RemoveRange(0, 2);
            }

            if (args.Length < 3 || args[0] != "--analyzer" || files.Count == 0)
            {
                Console.Error.WriteLine("usage: Nosfy.ExampleRunner --analyzer <rule-set.dll> [--root-namespace <namespace>] <file.nosfy>...");
                return 2;
            }

            var runner = new ExampleRunner(LoadAnalyzers(Path.GetFullPath(args[1])), rootNamespace);
            var failures = 0;
            var passed = 0;
            foreach (var path in files)
            {
                var result = await runner.RunFileAsync(Path.GetFullPath(path), File.ReadAllText(path));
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
