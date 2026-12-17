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
    /// and rules, which name namespaces and types, and that a name in a condition can be a selector
    /// or a typeset.
    /// Its check is the example runner's first two stages and the compiles of its third: the
    /// packages restore, the preludes compile, the names resolve, and each example's C# compiles.
    /// </summary>
    public sealed class NosfyLanguage
    {
        /// <summary>
        /// The class name the server compiles each file as, whatever the file's name. The runner
        /// takes it from the path, so the check gives it the same.
        /// </summary>
        private const string ClassName = "Rules";

        /// <summary>The experimental client capability that says the client answers <c>nuget/download</c> and <c>nuget/versions</c>.</summary>
        public const string ClientPackages = "nugetPackages";

        private readonly NosfyHost _host;
        private readonly object _lock = new();
        private ExampleRunner.ExampleRunner? _runner;
        private PackageRestore? _packages;
        private bool _packagesMade;

        /// <summary>The services of the workspace a run's fixes run in, from the host.</summary>
        private readonly System.Lazy<Microsoft.CodeAnalysis.Host.HostServices> _fixWorkspace;

        private NosfyLanguage(NosfyHost host)
        {
            _host = host;
            _fixWorkspace = new(host.FixWorkspace);
        }

        /// <summary>
        /// The packages' restore, made for the client at the first check or run, and shared by
        /// every check and run, so a target and set of packages restore once. A client with
        /// <see cref="ClientPackages"/> downloads the packages (see <see cref="ClientFeed"/>), and
        /// the host says what resolves them. Null for another client: the runner's default restore.
        /// </summary>
        private PackageRestore? PackagesFor(MiniDsl.LanguageServer.Server.DslClient client)
        {
            lock (_lock)
            {
                if (!_packagesMade)
                {
                    _packages = client.Supports(ClientPackages)
                        ? new PackageRestore(System.IO.Path.Combine(ClientFeed.Directory, "lists"), _host.ClientPackages(ClientFeed.For(client)))
                        : null;
                    _packagesMade = true;
                }

                return _packages;
            }
        }

        /// <summary>The runner for checks: without an analyzer, it only compiles.</summary>
        private ExampleRunner.ExampleRunner RunnerFor(MiniDsl.LanguageServer.Server.DslClient client)
        {
            var packages = PackagesFor(client);
            lock (_lock)
            {
                return _runner ??= new ExampleRunner.ExampleRunner(ImmutableArray<DiagnosticAnalyzer>.Empty, packages: packages);
            }
        }

        /// <summary>Nosfy's language, for a server in <paramref name="host"/>; each language keeps its own restore and runner.</summary>
        public static DslLanguage Create(NosfyHost host)
        {
            var language = new NosfyLanguage(host);
            return GeneratedLanguage.Create(typeof(NosfyCompiler), "nosfy", Compile) with
            {
                SymbolKindOf = node => node.Kind switch
                {
                    "Selector" => SymbolKind.Function,
                    "Typeset" => SymbolKind.Enum,
                    "Rule" => SymbolKind.Class,
                    _ => null,
                },
                Classify = Classify,
                CompleteTerminal = (terminal, analysis, offset) => terminal == "Identifier" ? Selectors(analysis) : Enumerable.Empty<CompletionItem>(),
                Check = language.CheckAsync,
                Run = language.RunAsync,
            };
        }

        /// <summary>Compiles a file as the generator does, with a sweep, as a rule set named Rules.</summary>
        private static object Compile(string text) =>
            NosfyCompiler.Compile<BoundRuleSet>(text, new BindOptions(ClassName, Source: SourceText.From(text)), sweep: true);

        /// <summary>
        /// The runner's problems, each in a stage of its own: <c>c#</c> for a compiler error,
        /// <c>restore</c> for a package that doesn't restore, and <c>examples</c> for a name that
        /// doesn't resolve. A file with compile errors gives none.
        /// </summary>
        private async Task<ImmutableArray<TextProblem>> CheckAsync(CheckRequest request, CancellationToken cancellationToken)
        {
            var found = await RunnerFor(request.Client).CompileFileAsync($"{ClassName}.nosfy", request.Text, cancellationToken);
            return found.Select(d => new TextProblem(StageOf(d.Id), new MiniDsl.LanguageServer.TextSpan(d.Span.Start, d.Span.Length), d.Message, IsError: !d.IsWarning, d.Id)).ToImmutableArray();
        }

        /// <summary>
        /// Runs the file's examples, as the build's example run does: builds the file's analyzer
        /// (see <see cref="RuleSetBuild"/>), then checks each example against it with the runner.
        /// The run fails when an example fails or anything else the runner finds is wrong. The
        /// analyzer's C# files are the C# files the client has open, as a playground opens an
        /// example's, or else those the host finds for the file's project (see <see cref="NosfyHost"/>).
        /// </summary>
        private async Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken)
        {
            var path = request.Path;
            var packages = PackagesFor(request.Client);
            var open = request.OtherFiles
                .Where(f => f.LanguageId == "csharp")
                .Select(f => new RuleSetBuild.CSharpFile(f.Path, f.Text))
                .ToImmutableArray();
            var (files, rootNamespace) = open.IsEmpty ? _host.RulesProject(path) : (open, null);
            var input = new RuleSetBuild.Input(path, request.Text, files, rootNamespace);
            var built = await Task.Run(() => RuleSetBuild.Build(input, cancellationToken), cancellationToken);
            if (built.Analyzer is not { } analyzer)
            {
                return new RunResult(string.Join("\n", built.Problems.Insert(0, built.Heading)), Succeeded: false);
            }

            // A runner of its own: the runner finds the analyzer by its type's name, which every build of the file shares.
            var result = await new ExampleRunner.ExampleRunner(ImmutableArray.Create(analyzer), rootNamespace, packages, workspaceHost: _fixWorkspace.Value).RunFileAsync(path, request.Text);
            var counts = $"{result.Passed} passed, {result.Failed} failed.";
            var failures = result.Failures
                .OrderBy(f => f.Span.Start)
                .Select(f => $"Line {f.Start.Line + 1}: {f.Id}: {f.Message}");
            return new RunResult(
                string.Join("\n", result.Failures.IsEmpty ? new[] { counts } : failures.Prepend("").Prepend(counts)),
                Succeeded: result.Failures.All(f => f.IsWarning));
        }

        private static string StageOf(string id) =>
            id.StartsWith("CS") ? "C#"
            : id.StartsWith("NU") || id == "NOSFY012" ? "Restore"
            : "Examples";

        internal static TokenClass? Classify(SyntaxToken token, ImmutableArray<SyntaxNode> path) => token.Kind switch
        {
            "Keyword" => ClassifyKeyword(token, path[^1]),
            "Identifier" => ClassifyName(token, path),
            _ => null,
        };

        /// <summary>
        /// A keyword by what it is in the node around it, since one word has several places: 'base'
        /// is a key in `base=A`, a function in `base(A)` and a part in `forbid base A`.
        /// </summary>
        private static TokenClass? ClassifyKeyword(SyntaxToken token, SyntaxNode within) => Next(within, token) switch
        {
            "=" => (TokenClass)SemanticTokenType.Property,
            "(" => (TokenClass)SemanticTokenType.Function,
            _ => within.Kind switch
            {
                "SymbolKind" => (TokenClass)SemanticTokenType.Type,
                "ModifierKeyword" or "Access" or "Accessibility" => SemanticTokenType.Modifier,
                "Severity" or "Capitalization" => SemanticTokenType.EnumMember,
                _ => null,
            },
        };

        private static TokenClass? ClassifyName(SyntaxToken token, ImmutableArray<SyntaxNode> path)
        {
            var within = path[^1].Kind;
            return within switch
            {
                "Selector" => ((TokenClass)SemanticTokenType.Function).With(SemanticTokenModifier.Declaration),
                "Typeset" => ((TokenClass)SemanticTokenType.Type).With(SemanticTokenModifier.Declaration),
                "Rule" => ((TokenClass)SemanticTokenType.EnumMember).With(SemanticTokenModifier.Declaration),
                "Filter" or "FixAction" => SemanticTokenType.Method,
                "NamePart" when IsSelectorName(path) => SemanticTokenType.Function,
                "QualifiedName" or "Alias" => SemanticTokenType.Namespace,
                "NamePart" => SemanticTokenType.Type,
                _ => null,
            };
        }

        /// <summary>
        /// Whether a name part is a name of one identifier in a test, which names a selector, an
        /// alias or a C# type keyword: a Pattern of one NamePart, without type arguments.
        /// </summary>
        private static bool IsSelectorName(ImmutableArray<SyntaxNode> path) =>
            path.Length >= 3
            && path[^1].Children.Count() == 1
            && path[^2].Kind == "PatternPart"
            && path[^3] is { Kind: "Pattern" } pattern
            && pattern.Children.Count() == 1;

        /// <summary>The text of the token after <paramref name="token"/> in <paramref name="node"/>.</summary>
        private static string? Next(SyntaxNode node, SyntaxToken token) =>
            node.Tokens().SkipWhile(t => t != token).Skip(1).FirstOrDefault()?.Text;

        /// <summary>The file's selectors and typesets, which a name in a condition can refer to.</summary>
        private static IEnumerable<CompletionItem> Selectors(DocumentAnalysis analysis) =>
            Nodes(analysis.Root)
                .Where(n => n.Kind is "Selector" or "Typeset")
                .Select(n => (Kind: n.Kind, Name: n.Tokens().FirstOrDefault(t => t.Kind == "Identifier")?.Text))
                .Where(n => n.Name != null)
                .GroupBy(n => n.Name)
                .Select(n => n.First().Kind == "Typeset"
                    ? new CompletionItem { Label = n.Key!, Kind = CompletionItemKind.Enum, Detail = "typeset" }
                    : new CompletionItem { Label = n.Key!, Kind = CompletionItemKind.Function, Detail = "selector" });

        private static IEnumerable<SyntaxNode> Nodes(SyntaxNode node) =>
            node.Children.OfType<SyntaxNode>().SelectMany(Nodes).Prepend(node);
    }
}
