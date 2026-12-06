using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using MiniDsl.LanguageServer;
using Nosfy.Compiler.Binding;
using Nosfy.Compiler.Language;
using Nosfy.ExampleRunner;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nosfy.LanguageServer
{
    /// <summary>
    /// Nosfy for MiniDsl's language server: the generated compiler, read by
    /// <see cref="GeneratedLanguage"/>, with what only Nosfy knows: which names declare selectors
    /// and rules, which name namespaces and types, and that a name in a condition can be a selector.
    /// Its check is the example runner's first two stages and the compiles of its third: the
    /// packages restore, the preludes compile, the names resolve, and each example's C# compiles.
    /// </summary>
    public static class NosfyLanguage
    {
        /// <summary>
        /// The class name the server compiles each file as, whatever the file's name. The runner
        /// takes it from the path, so the check gives it the same.
        /// </summary>
        private const string ClassName = "Rules";

        /// <summary>
        /// Without an analyzer, the runner only compiles. One runner serves every file, so a
        /// target and set of packages restore once.
        /// </summary>
        private static readonly ExampleRunner.ExampleRunner Runner = new(ImmutableArray<DiagnosticAnalyzer>.Empty);

        public static DslLanguage Create() =>
            GeneratedLanguage.Create(typeof(NosfyGrammar), "nosfy", Compile) with
            {
                SymbolKindOf = node => node.Kind switch
                {
                    "Selector" => SymbolKind.Function,
                    "Rule" => SymbolKind.Class,
                    _ => null,
                },
                Classify = Classify,
                CompleteTerminal = (terminal, analysis, offset) => terminal == "Identifier" ? Selectors(analysis) : Enumerable.Empty<CompletionItem>(),
                Check = CheckAsync,
            };

        /// <summary>Compiles a file as the generator does, with a sweep, as a rule set named Rules.</summary>
        private static object Compile(string text) =>
            NosfyGrammar.Compile<BoundRuleSet>(text, new BindOptions(ClassName, Source: SourceText.From(text)), sweep: true);

        /// <summary>
        /// The runner's problems, each in a stage of its own: <c>c#</c> for a compiler error,
        /// <c>restore</c> for a package that doesn't restore, and <c>examples</c> for a name that
        /// doesn't resolve. A file with compile errors gives none.
        /// </summary>
        private static async Task<ImmutableArray<TextProblem>> CheckAsync(CheckRequest request, CancellationToken cancellationToken)
        {
            var found = await Runner.CompileFileAsync($"{ClassName}.nosfy", request.Text, cancellationToken);
            return found.Select(d => new TextProblem(StageOf(d.Id), new MiniDsl.LanguageServer.TextSpan(d.Span.Start, d.Span.Length), d.Message, IsError: true, d.Id)).ToImmutableArray();
        }

        private static string StageOf(string id) =>
            id.StartsWith("CS") ? "C#"
            : id.StartsWith("NU") || id == "NOSFY012" ? "Restore"
            : "Examples";

        private static TokenClass? Classify(SyntaxToken token, ImmutableArray<SyntaxNode> path)
        {
            if (token.Kind != "Identifier")
            {
                return null;
            }

            var within = path[^1].Kind;
            return within switch
            {
                "Selector" => ((TokenClass)SemanticTokenType.Function).With(SemanticTokenModifier.Declaration),
                "Rule" => ((TokenClass)SemanticTokenType.EnumMember).With(SemanticTokenModifier.Declaration),
                "Primary" or "FixAction" when Previous(path[^1], token) == "custom" => SemanticTokenType.Method,
                "Primary" => SemanticTokenType.Function,
                "QualifiedName" or "Using" => SemanticTokenType.Namespace,
                "NamePart" => SemanticTokenType.Type,
                _ => null,
            };
        }

        /// <summary>The text of the token before <paramref name="token"/> in <paramref name="node"/>.</summary>
        private static string? Previous(SyntaxNode node, SyntaxToken token) =>
            node.Tokens().TakeWhile(t => t != token).LastOrDefault()?.Text;

        /// <summary>The file's selectors, which a name in a condition can refer to.</summary>
        private static IEnumerable<CompletionItem> Selectors(DocumentAnalysis analysis) =>
            Nodes(analysis.Root)
                .Where(n => n.Kind == "Selector")
                .Select(n => n.Tokens().FirstOrDefault(t => t.Kind == "Identifier")?.Text)
                .OfType<string>()
                .Distinct()
                .Select(name => new CompletionItem { Label = name, Kind = CompletionItemKind.Function, Detail = "selector" });

        private static IEnumerable<SyntaxNode> Nodes(SyntaxNode node) =>
            node.Children.OfType<SyntaxNode>().SelectMany(Nodes).Prepend(node);
    }
}
