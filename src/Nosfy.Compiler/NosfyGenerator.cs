using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Binding;
using Nosfy.Compiler.Generation;
using Nosfy.Compiler.Language;

namespace Nosfy.Compiler
{
    /// <summary>
    /// Compiles each .nosfy file in AdditionalFiles to a DiagnosticAnalyzer, and adds the engine's
    /// source, which the analyzers derive from. Problems in a rules file are reported as NOSFY
    /// diagnostics at their place in that file.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class NosfyGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            // The engine, which every generated analyzer derives from, compiles into the analyzers project.
            context.RegisterPostInitializationOutput(output =>
            {
                foreach (var (hintName, text) in EngineSource.Files)
                {
                    output.AddSource(hintName, SourceText.From(text, System.Text.Encoding.UTF8));
                }
            });

            var files = context.AdditionalTextsProvider
                .Where(file => file.Path.EndsWith(".nosfy", StringComparison.OrdinalIgnoreCase));

            // `custom` binds to methods in the rules project's source. The catalog compares by value,
            // so an edit elsewhere in the project doesn't rerun the rules compiler.
            var customs = context.CompilationProvider.Select((compilation, cancellationToken) => CustomMethods.From(compilation, cancellationToken));

            // A file without a `namespace` line takes the project's RootNamespace, which build/Nosfy.targets
            // makes visible to the compiler.
            var rootNamespace = context.AnalyzerConfigOptionsProvider.Select((options, _) =>
                options.GlobalOptions.TryGetValue("build_property.RootNamespace", out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null);

            context.RegisterSourceOutput(
                files.Combine(customs.Combine(rootNamespace)),
                (spc, pair) => Generate(spc, pair.Left, pair.Right.Left, pair.Right.Right));
        }

        private static void Generate(SourceProductionContext context, AdditionalText file, CustomMethods customs, string? rootNamespace)
        {
            var text = file.GetText(context.CancellationToken);
            if (text == null)
            {
                return;
            }

            try
            {
                var result = Compile(file.Path, text.ToString(), customs, rootNamespace);
                foreach (var diagnostic in result.Diagnostics)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        diagnostic.Descriptor,
                        Location.Create(file.Path, diagnostic.Span, text.Lines.GetLinePositionSpan(diagnostic.Span)),
                        diagnostic.Arguments));
                }

                if (result.RuleSet is { } ruleSet)
                {
                    context.AddSource($"{ruleSet.Namespace}.{ruleSet.ClassName}.g.cs", SourceText.From(Emitter.Emit(ruleSet), System.Text.Encoding.UTF8));
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    NosfyDiagnostics.GeneratorCrash,
                    Location.Create(file.Path, default, default),
                    file.Path,
                    $"{e.GetType().Name}: {e.Message} {e.StackTrace?.Replace("\n", " ")}"));
            }
        }

        /// <summary>
        /// Parses and binds one rules file. The binder runs even when there are syntax
        /// errors, so every error shows at once; the rule set is generated only when there are none.
        /// Public for tests and tools. The file name, without its extension, is the generated
        /// analyzer's class name: Minimal.nosfy gives class Minimal. Its namespace is the file's
        /// `namespace` line, or else <paramref name="rootNamespace"/>. Without <paramref name="customs"/>,
        /// `custom` conditions are not checked against the rules project, so the result is for
        /// reading, not for emitting.
        /// </summary>
        public static CompileResult Compile(string path, string text, CustomMethods? customs = null, string? rootNamespace = null)
        {
            var options = new BindOptions(System.IO.Path.GetFileNameWithoutExtension(path), customs, rootNamespace, SourceText.From(text));
            var compilation = NosfyCompiler.Compile<BoundRuleSet>(text, options, sweep: true);
            return new CompileResult(compilation.Syntax, compilation.Value, compilation.Problems.Select(NosfyDiagnostics.From).ToImmutableArray());
        }
    }

    /// <param name="Syntax">The parsed file, always present.</param>
    /// <param name="RuleSet">Null when the file has errors.</param>
    public sealed record CompileResult(NosfyGrammar.FileSyntax Syntax, BoundRuleSet? RuleSet, ImmutableArray<NosfyDiagnostic> Diagnostics)
    {
        public bool HasErrors => Diagnostics.Any(d => d.IsError);
    }
}
