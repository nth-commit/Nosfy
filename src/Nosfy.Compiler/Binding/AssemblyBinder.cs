using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using Kind = Nosfy.Compiler.Language.NosfyGrammar.Kind;
using Node = Nosfy.Compiler.Language.NosfyGrammar.Node;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds the file's `assembly` items, and finds the names in its rules and selectors that
    /// those assemblies provide, which the generated analyzer checks in the assembly itself.
    /// </summary>
    internal static class AssemblyBinder
    {
        /// <summary>Letters, digits and '_', in parts joined by '.' or '-'.</summary>
        private static readonly Regex NamePattern = new Regex(@"^\w+([.-]\w+)*$", RegexOptions.CultureInvariant);

        public static Bound<ImmutableArray<BoundAssembly>> Bind(IEnumerable<Node> items, AliasFacts aliases)
        {
            var problems = new List<Problem>();
            var assemblies = ImmutableArray.CreateBuilder<BoundAssembly>();
            var provided = new Dictionary<(string Name, bool Below), string>();
            foreach (var item in items.Where(item => item.Kind == Kind.Assembly))
            {
                // An assembly the parser stopped in before its name has its error.
                var syntax = new NosfyGrammar.AssemblySyntax(item);
                if (syntax.String is not { } name)
                {
                    continue;
                }

                if (!NamePattern.IsMatch(name.Text))
                {
                    problems.Add(Error(name.Token.Span, $"'{name.Text}' isn't an assembly name; give the project's AssemblyName, as in \"Contoso.Orders\""));
                }
                else if (assemblies.Any(a => string.Equals(a.Name, name.Text, StringComparison.OrdinalIgnoreCase)))
                {
                    problems.Add(Error(name.Token.Span, $"The assembly '{name.Text}' is already described; put its 'provides' lines together"));
                }

                var provides = ImmutableArray.CreateBuilder<BoundProvides>();
                foreach (var line in syntax.Provideses.Where(line => line.Node.ErrorAtEnd() == null))
                {
                    var bound = BindProvides(line, aliases);
                    problems.AddRange(bound.Problems);
                    if (!bound.HasValue)
                    {
                        continue;
                    }

                    var value = bound.Value;
                    if (provided.TryGetValue((value.Name, value.Below), out var owner))
                    {
                        problems.Add(Error(value.Span, $"'{value}' is already provided by the assembly '{owner}'"));
                        continue;
                    }

                    provided.Add((value.Name, value.Below), name.Text);
                    provides.Add(value);
                }

                assemblies.Add(new BoundAssembly(name.Text, provides.ToImmutable()));
            }

            return Bound<ImmutableArray<BoundAssembly>>.Of(assemblies.ToImmutable()).With(problems);
        }

        /// <summary>An exact name, or one followed by `.**`, so that the longest name is always the closest.</summary>
        private static Bound<BoundProvides> BindProvides(NosfyGrammar.ProvidesSyntax line, AliasFacts aliases)
        {
            var parts = line.PatternParts;
            var span = TextSpan.FromBounds(parts[0].Node.Span.Start, parts[parts.Count - 1].Node.Span.End);
            var below = parts[parts.Count - 1].Choice is NosfyGrammar.AnySegmentsPatternPartSyntax;
            var names = parts.Take(below ? parts.Count - 1 : parts.Count).Select(part => part.Choice?.Value as NosfyGrammar.NamePartSyntax).ToList();
            if (names.Count == 0 || names.Any(name => name == null))
            {
                return Fail<BoundProvides>(Error(span, "'provides' takes an exact name, or one followed by '.**' for everything under it, as in 'Contoso.Orders.**'"));
            }

            return ReferenceBinder.BindDeclaredName(names!, aliases).Select(name => new BoundProvides(name, below, span));
        }

        /// <summary>
        /// Every name the analyzer checks in the assembly that provides it, each once, at its first
        /// place: the names and patterns of selectors and rules, and of `provides` lines.
        /// </summary>
        public static ImmutableArray<BoundProvidedName> Provided(ImmutableArray<BoundAssembly> assemblies, ImmutableArray<BoundSelector> selectors, ImmutableArray<BoundRule> rules, SourceText? source)
        {
            if (assemblies.IsEmpty)
            {
                return ImmutableArray<BoundProvidedName>.Empty;
            }

            var mentioned = selectors.Select(selector => selector.Condition)
                .Concat(rules.SelectMany(rule => rule.Cases).Select(@case => BoundNames.Condition(@case.Effect)))
                .SelectMany(BoundNames.In)
                .Select(name => (Name: name, Assembly: name.Kind switch
                {
                    BoundNameKind.Glob => BoundAssembly.ProvidingAll(assemblies, name.Reference),
                    BoundNameKind.Attribute => BoundAssembly.ProvidingAttribute(assemblies, name.Reference),
                    _ => BoundAssembly.Providing(assemblies, name.Reference),
                }));
            var listed = assemblies.SelectMany(assembly => assembly.Provides, (assembly, provides) =>
                (Name: new BoundName(provides.ToString(), provides.Span, provides.Below ? BoundNameKind.Glob : BoundNameKind.Symbol), Assembly: (BoundAssembly?)assembly));
            var names = mentioned.Concat(listed)
                .Where(provided => provided.Assembly != null)
                .OrderBy(provided => provided.Name.Span.Start)
                .GroupBy(provided => (provided.Assembly!.Name, provided.Name.Reference, provided.Name.Kind))
                .Select(same => new BoundProvidedName(same.Key.Name, same.Key.Reference, same.Key.Kind, source?.Lines.GetLinePosition(same.First().Name.Span.Start) ?? default));

            // A name with parameter lists needs an overload that matches them, each written form once.
            var overloads = selectors.Select(selector => selector.Condition)
                .Concat(rules.SelectMany(rule => rule.Cases).Select(@case => BoundNames.Condition(@case.Effect)))
                .SelectMany(BoundNames.WithParameters)
                .Select(overload => (Overload: overload, Assembly: BoundAssembly.Providing(assemblies, overload.Name.Reference)))
                .Where(provided => provided.Assembly != null)
                .OrderBy(provided => provided.Overload.Name.Span.Start)
                .Select(provided => (provided.Overload, provided.Assembly, Written: source == null ? BoundNames.Definition(provided.Overload.Name.Reference) : provided.Overload.Written(source)))
                .GroupBy(provided => (provided.Assembly!.Name, provided.Written))
                .Select(same => new BoundProvidedName(
                    same.Key.Name,
                    same.First().Overload.Name.Reference,
                    BoundNameKind.Overload,
                    source?.Lines.GetLinePosition(same.First().Overload.Name.Span.Start) ?? default,
                    same.Key.Written,
                    same.First().Overload.Encoded));
            return names.Concat(overloads).OrderBy(name => name.Position).ToImmutableArray();
        }
    }
}
