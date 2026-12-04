using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Rules.Compiler.Binding;

namespace Rules.ExampleRunner
{
    /// <summary>
    /// What every example in a rules file compiles with: the examples target's reference
    /// assemblies, an assembly per named prelude, and the source of the unnamed preludes.
    /// </summary>
    public sealed class ExampleSetup
    {
        public static readonly CSharpParseOptions ParseOptions = new CSharpParseOptions(LanguageVersion.Preview);

        private static readonly CSharpCompilationOptions CompilationOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);

        private readonly Dictionary<SyntaxTree, BoundPrelude> _preludes;

        private ExampleSetup(
            string target,
            CSharpCompilation compilation,
            Dictionary<SyntaxTree, BoundPrelude> preludes,
            ImmutableArray<(BoundPrelude Prelude, Diagnostic Error)> errors)
        {
            Target = target;
            Compilation = compilation;
            _preludes = preludes;
            Errors = errors;
        }

        public string Target { get; }

        /// <summary>The unnamed preludes and every reference, without an example: what each example adds to.</summary>
        public CSharpCompilation Compilation { get; }

        /// <summary>C# errors in the preludes, each with its prelude. When there are any, examples can't be checked.</summary>
        public ImmutableArray<(BoundPrelude Prelude, Diagnostic Error)> Errors { get; }

        /// <summary>
        /// Compiles the preludes. Named preludes compile in file order, each seeing the named
        /// preludes before it; the unnamed preludes then compile together, seeing all of them.
        /// The first named prelude with errors stops the rest, which would only report it again.
        /// </summary>
        public static ExampleSetup Create(string target, IEnumerable<BoundPrelude> preludes)
        {
            var all = preludes.ToList();
            var references = ReferenceAssemblies.For(target).ToList();
            var trees = new Dictionary<SyntaxTree, BoundPrelude>();
            var errors = ImmutableArray.CreateBuilder<(BoundPrelude, Diagnostic)>();

            foreach (var prelude in all.Where(p => p.AssemblyName != null))
            {
                var tree = Parse(prelude.Code, prelude.AssemblyName + ".cs");
                trees.Add(tree, prelude);
                var assembly = CSharpCompilation.Create(prelude.AssemblyName, new[] { tree }, references, CompilationOptions);
                var assemblyErrors = ErrorsIn(assembly).ToList();
                if (assemblyErrors.Count > 0)
                {
                    errors.AddRange(assemblyErrors.Select(e => (prelude, e)));
                    return new ExampleSetup(target, CSharpCompilation.Create("Example", references: references), trees, errors.ToImmutable());
                }

                references.Add(assembly.ToMetadataReference());
            }

            var shared = new List<SyntaxTree>();
            foreach (var (prelude, index) in all.Where(p => p.AssemblyName == null).Select((p, i) => (p, i)))
            {
                var tree = Parse(prelude.Code, $"Prelude{index + 1}.cs");
                trees.Add(tree, prelude);
                shared.Add(tree);
            }

            var compilation = CSharpCompilation.Create("Example", shared, references, CompilationOptions);
            foreach (var error in ErrorsIn(compilation))
            {
                // An error without a place in the source (rare) goes on the first unnamed prelude.
                var prelude = error.Location.SourceTree is { } tree && trees.TryGetValue(tree, out var p) ? p : trees[shared[0]];
                errors.Add((prelude, error));
            }

            return new ExampleSetup(target, compilation, trees, errors.ToImmutable());
        }

        public static SyntaxTree Parse(string code, string path) => CSharpSyntaxTree.ParseText(code, ParseOptions, path);

        /// <summary>The prelude a syntax tree of <see cref="Compilation"/> came from, if any.</summary>
        public BoundPrelude? PreludeOf(SyntaxTree? tree) => tree != null && _preludes.TryGetValue(tree, out var prelude) ? prelude : null;

        private static IEnumerable<Diagnostic> ErrorsIn(Compilation compilation) =>
            compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);
    }
}
