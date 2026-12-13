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
    /// What a file says before anything binds: its lines, its namespace, its aliases, its
    /// selectors' and typesets' names and its rules' IDs. <see cref="NosfyGrammar"/>'s Prepare reads it from the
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
            ImmutableArray<NosfyGrammar.AliasSyntax> aliasLines,
            ImmutableArray<Node> items,
            (string Name, string? Error) ruleSetNamespace,
            AliasFacts aliases,
            SelectorFacts selectors,
            ImmutableDictionary<string, Node> firstRuleWithId)
        {
            Options = options;
            Header = header;
            MisplacedHeaders = misplacedHeaders;
            AliasLines = aliasLines;
            Items = items;
            Namespace = ruleSetNamespace;
            Aliases = aliases;
            Selectors = selectors;
            FirstRuleWithId = firstRuleWithId;
        }

        /// <summary>What the caller and the rules project give the file.</summary>
        public BindOptions Options { get; }

        /// <summary>The file's first line, as <see cref="TreeReading.ReadHeader"/> reads it.</summary>
        public (string? Namespace, TextSpan? Span, Token? Version, Node? Line) Header { get; }

        /// <summary>Header lines after the first, which only the first line can be.</summary>
        public ImmutableArray<Node> MisplacedHeaders { get; }

        /// <summary>The aliases the parser read whole, in file order.</summary>
        public ImmutableArray<NosfyGrammar.AliasSyntax> AliasLines { get; }

        /// <summary>The file's items in order: aliases, selectors, rules, preludes, targets, packages and assemblies.</summary>
        public ImmutableArray<Node> Items { get; }

        /// <summary>The rule set's namespace, empty when there is none, and the error that says why.</summary>
        public (string Name, string? Error) Namespace { get; }

        /// <summary>The generated analyzer's full name, whose partial class holds `custom` methods.</summary>
        public string AnalyzerType => Namespace.Name + "." + Options.ClassName;

        public AliasFacts Aliases { get; }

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

            // An alias the parser stopped in has its error.
            var aliasLines = items
                .Where(item => item.Kind == Kind.Alias && item.ErrorAtEnd() == null)
                .Select(item => new NosfyGrammar.AliasSyntax(item))
                .ToImmutableArray();

            // The parser reported a header it read out of place.
            var misplacedHeaders = lines.Where(line => line.Node.Kind == Kind.Header && line.Misplaced == null).Select(line => line.Node).ToImmutableArray();

            var firstRuleWithId = items
                .Where(item => item.Kind == Kind.Rule)
                .Select(rule => (Id: RuleBinder.RuleId(new NosfyGrammar.RuleSyntax(rule)).Text, Rule: rule))
                .Where(rule => RuleBinder.IsRuleId(rule.Id))
                .Aggregate(ImmutableDictionary<string, Node>.Empty, (first, rule) => first.ContainsKey(rule.Id) ? first : first.Add(rule.Id, rule.Rule));

            var aliases = AliasFacts.Of(aliasLines);
            return new FileFacts(
                options,
                header,
                misplacedHeaders,
                aliasLines,
                items,
                NamespaceOf(header.Namespace, options.RootNamespace),
                aliases,
                SelectorFacts.Of(items, aliases),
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
    /// A file's aliases: `alias Name = Target` stands for the target where a name starts with it,
    /// wherever the alias is declared.
    /// Nothing checks the target itself, only the full names that start with it.
    /// </summary>
    internal sealed record AliasFacts(
        ImmutableDictionary<string, string> Targets,
        ImmutableArray<Problem> Errors)
    {
        public static AliasFacts Of(IEnumerable<NosfyGrammar.AliasSyntax> aliases) =>
            aliases.Aggregate(
                new AliasFacts(ImmutableDictionary<string, string>.Empty, ImmutableArray<Problem>.Empty),
                (read, alias) => read.With(alias));

        /// <summary>
        /// The parts of a name or pattern in full. Only a first part without type parameters can
        /// be an alias, since a generic one carries its arity.
        /// </summary>
        public ImmutableArray<string> Expand(ImmutableArray<string> parts) =>
            !parts.IsEmpty && Targets.TryGetValue(parts[0], out var target) ? parts.RemoveAt(0).InsertRange(0, target.Split('.')) : parts;

        private AliasFacts With(NosfyGrammar.AliasSyntax alias)
        {
            // A missing name was reported by the parser.
            if (alias.Identifier is not { } name || alias.QualifiedName is not { } qualified)
            {
                return this;
            }

            var target = string.Join(".", qualified.Identifiers.Select(i => i.Text));
            return ReferenceBinder.CSharpTypeNames.ContainsKey(name.Text) ? Reporting(name, $"'{name.Text}' is a C# type keyword, so it can't be an alias")
                : Targets.ContainsKey(name.Text) ? Reporting(name, $"An alias named '{name.Text}' is already defined")
                : this with { Targets = Targets.Add(name.Text, target) };
        }

        private AliasFacts Reporting(NosfyGrammar.IdentifierToken name, string message) =>
            this with { Errors = Errors.Add(BoundProblems.Error(name.Span, message)) };
    }

    /// <summary>
    /// A file's selectors and typesets by name, the first of each name, since a condition may
    /// refer to one defined after it. Selectors and typesets share one set of names, with the
    /// aliases. One the parser stopped in keeps its name.
    /// </summary>
    /// <param name="ByName">Each selector by name.</param>
    /// <param name="Typesets">Each typeset by name.</param>
    /// <param name="Names">The name of each selector and typeset that is the first of its name.</param>
    internal sealed record SelectorFacts(
        ImmutableDictionary<string, Node> ByName,
        ImmutableDictionary<string, Node> Typesets,
        ImmutableDictionary<Node, string> Names,
        ImmutableArray<Problem> Errors)
    {
        /// <summary>Whether a name is a typeset's, and no alias's.</summary>
        public bool IsTypeset(string name, AliasFacts aliases) => Typesets.ContainsKey(name) && !aliases.Targets.ContainsKey(name);

        public static SelectorFacts Of(IEnumerable<Node> items, AliasFacts aliases)
        {
            var named = items
                .Where(item => item.Kind is Kind.Selector or Kind.Typeset)
                .SelectMany(item => NameOf(item) is { } name ? new[] { (Node: item, Name: name) } : Array.Empty<(Node Node, Token Name)>())
                .ToList();
            var first = named.Aggregate(ImmutableDictionary<string, Node>.Empty, (found, item) => found.ContainsKey(item.Name.Text) ? found : found.Add(item.Name.Text, item.Node));
            var errors = named
                .Where(item => first[item.Name.Text] != item.Node)
                .Select(item => BoundProblems.Error(item.Name.Span, first[item.Name.Text].Kind == item.Node.Kind
                    ? $"A {What(item.Node)} named '{item.Name.Text}' is already defined"
                    : $"A {What(first[item.Name.Text])} is already named '{item.Name.Text}'; selectors and typesets share their names, so this {What(item.Node)} needs a name of its own"))
                .Concat(named
                    .Where(item => aliases.Targets.ContainsKey(item.Name.Text))
                    .Select(item => BoundProblems.Error(item.Name.Span, $"An alias is already named '{item.Name.Text}'; a {What(item.Node)} needs a name of its own")))
                .ToImmutableArray();
            return new SelectorFacts(
                first.Where(pair => pair.Value.Kind == Kind.Selector).ToImmutableDictionary(),
                first.Where(pair => pair.Value.Kind == Kind.Typeset).ToImmutableDictionary(),
                first.ToImmutableDictionary(pair => pair.Value, pair => pair.Key),
                errors);
        }

        private static Token? NameOf(Node item) => item.Kind == Kind.Selector
            ? new NosfyGrammar.SelectorSyntax(item).Identifier?.Token
            : new NosfyGrammar.TypesetSyntax(item).Identifier?.Token;

        private static string What(Node item) => item.Kind == Kind.Selector ? "selector" : "typeset";
    }
}
