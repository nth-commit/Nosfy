using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Language.TreeReading;
using Kind = Nosfy.Compiler.Language.NosfyGrammar.Kind;
using Node = Nosfy.Compiler.Language.NosfyGrammar.Node;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// What a file says before anything binds: its lines, its namespace, its usings, its
    /// selectors' names and its rules' IDs. <see cref="NosfyGrammar"/>'s Prepare reads it from the
    /// syntax alone, once, so every node sees the same facts whichever binds first. A fact the
    /// file gives twice keeps the first, and the rest are problems that the node that owns the
    /// syntax returns.
    /// </summary>
    internal sealed class FileFacts
    {
        private FileFacts(
            BindOptions options,
            (string? Namespace, TextSpan? Span, Token? Version, Node? Line) header,
            ImmutableArray<Node> misplacedHeaders,
            ImmutableArray<NosfyGrammar.UsingSyntax> usingLines,
            ImmutableArray<Node> items,
            (string Name, string? Error) ruleSetNamespace,
            UsingFacts usings,
            SelectorFacts selectors,
            ImmutableDictionary<string, Node> firstRuleWithId)
        {
            Options = options;
            Header = header;
            MisplacedHeaders = misplacedHeaders;
            UsingLines = usingLines;
            Items = items;
            Namespace = ruleSetNamespace;
            Usings = usings;
            Selectors = selectors;
            FirstRuleWithId = firstRuleWithId;
        }

        /// <summary>What the caller and the rules project give the file.</summary>
        public BindOptions Options { get; }

        /// <summary>The file's first line, as <see cref="TreeReading.ReadHeader"/> reads it.</summary>
        public (string? Namespace, TextSpan? Span, Token? Version, Node? Line) Header { get; }

        /// <summary>Header lines after the first, which only the first line can be.</summary>
        public ImmutableArray<Node> MisplacedHeaders { get; }

        /// <summary>The usings the parser read whole, in file order.</summary>
        public ImmutableArray<NosfyGrammar.UsingSyntax> UsingLines { get; }

        /// <summary>The file's items in order: selectors, rules, preludes, targets and packages.</summary>
        public ImmutableArray<Node> Items { get; }

        /// <summary>The rule set's namespace, empty when there is none, and the error that says why.</summary>
        public (string Name, string? Error) Namespace { get; }

        /// <summary>The generated analyzer's full name, whose partial class holds `custom` methods.</summary>
        public string AnalyzerType => Namespace.Name + "." + Options.ClassName;

        public UsingFacts Usings { get; }

        public SelectorFacts Selectors { get; }

        /// <summary>Each well-formed rule ID's first rule.</summary>
        public ImmutableDictionary<string, Node> FirstRuleWithId { get; }

        public static FileFacts Of(NosfyGrammar.FileSyntax file, BindOptions options)
        {
            var header = ReadHeader(file);
            var lines = FileLines(file).Where(line => line != header.Line).Select(Unwrap).ToList();
            var items = lines
                .Where(line => line.Node.Kind == Kind.Item)
                .Select(line => Unwrap(line.Node.Children.OfType<Node>().First()).Node)
                .ToImmutableArray();

            // A directive the parser stopped in has its error.
            var usingLines = lines
                .Where(line => line.Node.Kind == Kind.Using && line.Node.ErrorAtEnd() == null)
                .Select(line => new NosfyGrammar.UsingSyntax(line.Node))
                .ToImmutableArray();

            // The parser reported a header it read out of place.
            var misplacedHeaders = lines.Where(line => line.Node.Kind == Kind.Header && line.Misplaced == null).Select(line => line.Node).ToImmutableArray();

            var firstRuleWithId = items
                .Where(item => item.Kind == Kind.Rule)
                .Select(rule => (Id: RuleBinder.RuleId(new NosfyGrammar.RuleSyntax(rule)).Text, Rule: rule))
                .Where(rule => RuleBinder.IsRuleId(rule.Id))
                .Aggregate(ImmutableDictionary<string, Node>.Empty, (first, rule) => first.ContainsKey(rule.Id) ? first : first.Add(rule.Id, rule.Rule));

            return new FileFacts(
                options,
                header,
                misplacedHeaders,
                usingLines,
                items,
                NamespaceOf(header.Namespace, options.RootNamespace),
                UsingFacts.Of(usingLines),
                SelectorFacts.Of(items),
                firstRuleWithId);
        }

        /// <summary>The namespace line's, or the project's RootNamespace without one.</summary>
        private static (string Name, string? Error) NamespaceOf(string? declared, string? rootNamespace) =>
            declared is { } name ? (name, null)
            : string.IsNullOrWhiteSpace(rootNamespace) ? ("", "A rules file without a 'namespace' line takes its project's RootNamespace, and the project has none; start the file with a line such as 'namespace Contoso'")
            : !rootNamespace!.Split('.').All(Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier) ? ("", $"A rules file without a 'namespace' line takes its project's RootNamespace, and '{rootNamespace}' isn't a namespace; start the file with a line such as 'namespace Contoso', or set <RootNamespace> in the project")
            : (rootNamespace, null);
    }

    /// <summary>
    /// A file's usings: `using Alias = Name` gives an alias, `using Name` an import. Whether each
    /// names a real namespace or type is up to the compilation: the example runner checks it.
    /// </summary>
    internal sealed record UsingFacts(
        ImmutableDictionary<string, string> Aliases,
        ImmutableArray<string> Imports,
        ImmutableArray<BoundUsing> Bound,
        ImmutableArray<NosfyGrammar.Problem> Errors)
    {
        public static UsingFacts Of(IEnumerable<NosfyGrammar.UsingSyntax> usings) =>
            usings.Aggregate(
                new UsingFacts(ImmutableDictionary<string, string>.Empty, ImmutableArray<string>.Empty, ImmutableArray<BoundUsing>.Empty, ImmutableArray<NosfyGrammar.Problem>.Empty),
                (read, directive) => read.With(directive));

        private UsingFacts With(NosfyGrammar.UsingSyntax directive)
        {
            // A missing name was reported by the parser.
            if (directive.QualifiedName is not { } qualified)
            {
                return this;
            }

            var name = string.Join(".", qualified.Identifiers.Select(i => i.Text));
            var bound = Bound.Add(new BoundUsing(directive.Identifier?.Text, name, qualified.Node.Span));
            return directive.Identifier switch
            {
                { } alias when ReferenceBinder.CSharpTypeNames.ContainsKey(alias.Text) =>
                    this with { Errors = Errors.Add(BoundProblems.Error(alias.Span, $"'{alias.Text}' is a C# type keyword, so it can't be an alias")) },
                { } alias when Aliases.ContainsKey(alias.Text) =>
                    this with { Errors = Errors.Add(BoundProblems.Error(alias.Span, $"An alias named '{alias.Text}' is already defined")) },
                { } alias => this with { Aliases = Aliases.Add(alias.Text, name), Bound = bound },
                null when Imports.Contains(name) =>
                    this with { Errors = Errors.Add(BoundProblems.Error(qualified.Node.Span, $"'{name}' is already imported")) },
                null => this with { Imports = Imports.Add(name), Bound = bound },
            };
        }
    }

    /// <summary>
    /// A file's selectors by name, the first of each name, since a condition may refer to a
    /// selector defined after it. A selector the parser stopped in keeps its name.
    /// </summary>
    internal sealed record SelectorFacts(
        ImmutableDictionary<string, Node> ByName,
        ImmutableDictionary<Node, string> Names,
        ImmutableArray<NosfyGrammar.Problem> Errors)
    {
        public static SelectorFacts Of(IEnumerable<Node> items)
        {
            var named = items
                .Where(item => item.Kind == Kind.Selector)
                .SelectMany(item => new NosfyGrammar.SelectorSyntax(item).Identifier?.Token is { } name ? new[] { (Node: item, Name: name) } : Array.Empty<(Node Node, Token Name)>())
                .ToList();
            var byName = named.Aggregate(ImmutableDictionary<string, Node>.Empty, (first, selector) => first.ContainsKey(selector.Name.Text) ? first : first.Add(selector.Name.Text, selector.Node));
            var errors = named
                .Where(selector => byName[selector.Name.Text] != selector.Node)
                .Select(selector => BoundProblems.Error(selector.Name.Span, $"A selector named '{selector.Name.Text}' is already defined"))
                .ToImmutableArray();
            return new SelectorFacts(byName, byName.ToImmutableDictionary(pair => pair.Value, pair => pair.Key), errors);
        }
    }
}
