using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;
using Kind = Nosfy.Compiler.Language.NosfyGrammar.Kind;
using Node = Nosfy.Compiler.Language.NosfyGrammar.Node;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds a file as a whole: its header, its namespace and class name, and its items in
    /// order, each in the binder of its section.
    /// </summary>
    internal sealed class FileBinder : SectionBinder
    {
        public FileBinder(BindSession session)
            : base(session)
        {
        }

        public Bound<BoundRuleSet> Bind(NosfyGrammar.FileSyntax syntax)
        {
            var facts = Session.Facts;
            var className = facts.Options.ClassName;
            var header = facts.Header;
            var items = facts.Items;

            // Only the first line can be a header.
            var problems = facts.MisplacedHeaders
                .Select(FirstToken)
                .Select(keyword => SyntaxError(keyword.Span, $"Expected 'alias', 'rule', 'selector', 'typeset', 'prelude', 'target', 'framework', 'package' or 'assembly', found '{keyword.Text}'"))
                .ToList();

            // Errors about the file as a whole point at its namespace, or, without one, at its first alias or item.
            var headerSpan = header.Span ?? new TextSpan(
                facts.AliasLines.Select(u => u.Node.Span.Start)
                    .Concat(items.Where(i => i.Kind is Kind.Selector or Kind.Typeset or Kind.Rule || (i.Kind is Kind.Prelude or Kind.Target or Kind.Framework or Kind.Package or Kind.Assembly && i.ErrorAtEnd() == null)).Select(i => i.Span.Start))
                    .DefaultIfEmpty(0)
                    .Min(),
                0);

            if (facts.Namespace.Error is { } namespaceError)
            {
                problems.Add(Error(headerSpan, namespaceError));
            }

            // The file's name is the class's, so it has to be one C# accepts.
            if (!Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(className)
                || Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(className) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None)
            {
                problems.Add(Error(headerSpan, $"A rules file's name is its analyzer's class name, so '{className}' must be a C# identifier that isn't a keyword; rename the file, as in '{Suggest(className)}.nosfy'"));
            }

            if (header.Version is { } version && version.Text != "1")
            {
                problems.Add(Error(version.Span, $"Unknown language version {version.Text}; this compiler understands version 1"));
            }

            // The facts kept the first of each alias, selector and typeset name; the file reports the rest.
            problems.AddRange(facts.Aliases.Errors.Concat(facts.Selectors.Errors));
            var examples = ExampleSetupBinder.Bind(items);

            // Every selector and typeset binds, in file order, then every rule; one a condition
            // refers to binds sooner. Each reports its own problems.
            foreach (var named in items.Where(i => i.Kind is Kind.Selector or Kind.Typeset))
            {
                if (named.Kind == Kind.Selector)
                {
                    Session.Binding.Read<BoundPredicate>(new NosfyGrammar.SelectorSyntax(named));
                }
                else
                {
                    Session.Binding.Read<BoundPredicate>(new NosfyGrammar.TypesetSyntax(named));
                }
            }

            var bound = items
                .Where(item => item.Kind == Kind.Rule)
                .Select(rule => Session.Binding.Read<BoundRule>(new NosfyGrammar.RuleSyntax(rule)))
                .Where(rule => rule.HasValue)
                .Select(rule => rule.Value)
                .ToImmutableArray();
            var assemblies = AssemblyBinder.Bind(items, facts.Aliases);
            problems.AddRange(assemblies.Problems);
            var selectors = Selectors.Ordered();
            var provided = AssemblyBinder.Provided(assemblies.Value, selectors, bound, Session.Source);
            return examples
                .Select(setup => new BoundRuleSet(facts.Namespace.Name, className, selectors, bound, setup, assemblies.Value, provided))
                .After(problems);
        }

        /// <summary>A class name like the file name: "unresolved-name" gives "UnresolvedName", "default" gives "Default".</summary>
        private static string Suggest(string fileName)
        {
            var name = new StringBuilder();
            var startOfWord = true;
            foreach (var c in fileName)
            {
                if (!char.IsLetterOrDigit(c))
                {
                    startOfWord = true;
                    continue;
                }

                name.Append(startOfWord ? char.ToUpperInvariant(c) : c);
                startOfWord = false;
            }

            if (name.Length == 0)
            {
                return "Rules";
            }

            return char.IsDigit(name[0]) ? "_" + name : name.ToString();
        }
    }
}
