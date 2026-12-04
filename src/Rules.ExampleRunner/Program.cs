using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Rules.ExampleRunner
{
    /// <summary>
    /// Usage: Rules.ExampleRunner --analyzer &lt;rule-set.dll&gt; &lt;file.rules&gt;...
    ///
    /// Checks each rules file against the analyzer built from it (see <see cref="ExampleRunner"/>).
    /// Problems print in MSBuild's canonical error format, located in the rules file.
    /// </summary>
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            if (args.Length < 3 || args[0] != "--analyzer")
            {
                Console.Error.WriteLine("usage: Rules.ExampleRunner --analyzer <rule-set.dll> <file.rules>...");
                return 2;
            }

            var runner = new ExampleRunner(LoadAnalyzers(Path.GetFullPath(args[1])));
            var failures = 0;
            var passed = 0;
            foreach (var path in args.Skip(2))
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
