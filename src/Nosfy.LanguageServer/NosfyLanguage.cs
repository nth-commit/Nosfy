using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using MiniDsl.LanguageServer;
using Nosfy.Compiler.Binding;
using Nosfy.Compiler.Language;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nosfy.LanguageServer
{
    /// <summary>
    /// Nosfy for MiniDsl's language server: the generated compiler, read by
    /// <see cref="GeneratedLanguage"/>, with what only Nosfy knows: which names declare selectors
    /// and rules, which name namespaces and types, and that a name in a condition can be a selector.
    /// </summary>
    public static class NosfyLanguage
    {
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
            };

        /// <summary>Compiles a file as the generator does, with a sweep, as a rule set named Rules.</summary>
        private static object Compile(string text) =>
            NosfyGrammar.Compile<BoundRuleSet>(text, new BindOptions("Rules", Source: SourceText.From(text)), sweep: true);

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
