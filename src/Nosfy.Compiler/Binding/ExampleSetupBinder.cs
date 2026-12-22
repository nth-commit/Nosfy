using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using Kind = Nosfy.Compiler.Language.NosfyGrammar.Kind;
using Node = Nosfy.Compiler.Language.NosfyGrammar.Node;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds the items that set up how a file's examples compile: its preludes, its target, its
    /// shared frameworks and its packages.
    /// </summary>
    internal static class ExampleSetupBinder
    {
        /// <summary>A NuGet package ID: letters, digits and '_', in parts joined by '.' or '-'.</summary>
        private static readonly Regex PackageIdPattern = new Regex(@"^\w+([.-]\w+)*$", RegexOptions.CultureInvariant);

        /// <summary>One exact NuGet version: two to four numbers, then an optional SemVer prerelease and build.</summary>
        private static readonly Regex PackageVersionPattern = new Regex(
            @"^\d+(\.\d+){1,3}(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?(\+[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$",
            RegexOptions.CultureInvariant);

        /// <summary>The setup the file's items give its examples: each prelude, target, framework and package, in file order.</summary>
        public static Bound<BoundExamples> Bind(IEnumerable<Node> items)
        {
            // A prelude, target, framework or package the parser stopped in has its error.
            var setup = items.Where(item => item.ErrorAtEnd() == null).Aggregate(Setup.Empty, (read, item) => item.Kind switch
            {
                Kind.Prelude => BindPrelude(read, new NosfyGrammar.PreludeSyntax(item)),
                Kind.Target => BindTarget(read, new NosfyGrammar.TargetSyntax(item)),
                Kind.Framework => BindFramework(read, new NosfyGrammar.FrameworkSyntax(item)),
                Kind.Package => BindPackage(read, new NosfyGrammar.PackageSyntax(item)),
                _ => read,
            });

            // The target may come after the frameworks, so they're checked against it once all are read.
            var target = setup.Target?.String!.Text ?? TargetFrameworks.Default;
            if (TargetFrameworks.Supported.Contains(target) && !SharedFrameworks.Targets.Contains(target))
            {
                setup = setup.Frameworks.Aggregate(setup, (read, framework) => read.Reporting(Error(framework.Span,
                    $"'{framework.Name}' needs a .NET target, one of {string.Join(", ", SharedFrameworks.Targets)}; '{target}' has no shared frameworks")));
            }

            return Bound<BoundExamples>.Of(new BoundExamples(target, setup.Frameworks, setup.Packages, setup.Preludes))
                .With(setup.Problems);
        }

        /// <summary>Binds a framework, and leaves out one that isn't supported or is already referenced.</summary>
        private static Setup BindFramework(Setup setup, NosfyGrammar.FrameworkSyntax framework)
        {
            var name = framework.String!;
            if (string.Equals(name.Text, SharedFrameworks.Base, StringComparison.OrdinalIgnoreCase))
            {
                return setup.Reporting(Error(name.Token.Span, $"'{SharedFrameworks.Base}' is the target's own framework, which 'target' brings in by itself; remove this line"));
            }

            var supported = SharedFrameworks.Supported.FirstOrDefault(s => string.Equals(s, name.Text, StringComparison.OrdinalIgnoreCase));
            if (supported == null)
            {
                return setup.Reporting(Error(name.Token.Span, $"Unknown framework '{name.Text}'; use {string.Join(", ", SharedFrameworks.Supported)}. A library that ships on NuGet goes in a 'package' instead"));
            }

            if (supported != name.Text)
            {
                return setup.Reporting(Error(name.Token.Span, $"Write the framework's name as '{supported}'"));
            }

            if (setup.Frameworks.Any(f => f.Name == supported))
            {
                return setup.Reporting(Error(framework.Node.Span, $"The framework '{supported}' is already referenced"));
            }

            return setup with { Frameworks = setup.Frameworks.Add(new BoundFramework(supported, framework.Node.Span)) };
        }

        private static Setup BindPrelude(Setup setup, NosfyGrammar.PreludeSyntax prelude)
        {
            if (prelude.PreludeAssembly?.String is { } name)
            {
                if (!IsAssemblyName(name.Text))
                {
                    setup = setup.Reporting(Error(name.Token.Span, $"'{name.Text}' isn't an assembly name; use a dotted name such as \"Contoso.Stubs\""));
                }
                else if (setup.PreludeNames.Contains(name.Text))
                {
                    setup = setup.Reporting(Error(name.Token.Span, $"A prelude named '{name.Text}' is already defined"));
                }
                else
                {
                    setup = setup with { PreludeNames = setup.PreludeNames.Add(name.Text) };
                }
            }

            return setup with { Preludes = setup.Preludes.Add(new BoundPrelude(prelude.PreludeAssembly?.String?.Text, prelude.CodeBlock!.Text, prelude.CodeBlock.Token.Span)) };
        }

        private static Setup BindTarget(Setup setup, NosfyGrammar.TargetSyntax target)
        {
            if (setup.Target != null)
            {
                return setup.Reporting(Error(target.Node.Span, "A file has at most one 'target'"));
            }

            var framework = target.String!.Text;
            if (!TargetFrameworks.Supported.Contains(framework))
            {
                setup = setup.Reporting(Error(target.String.Token.Span, $"Unknown target '{framework}'; use one of {string.Join(", ", TargetFrameworks.Supported)}"));
            }

            return setup with { Target = target };
        }

        /// <summary>Binds a package, and leaves out one whose ID is already referenced.</summary>
        private static Setup BindPackage(Setup setup, NosfyGrammar.PackageSyntax package)
        {
            var id = package.Strings[0];
            var version = package.Strings[1];
            if (!PackageIdPattern.IsMatch(id.Text) || id.Text.Length > 100)
            {
                setup = setup.Reporting(Error(id.Token.Span, $"'{id.Text}' isn't a package ID; an ID is letters, digits, '.', '-' and '_', as in 'Microsoft.EntityFrameworkCore'"));
            }
            else if (setup.Packages.Any(p => string.Equals(p.Id, id.Text, StringComparison.OrdinalIgnoreCase)))
            {
                return setup.Reporting(Error(package.Node.Span, $"The package '{id.Text}' is already referenced"));
            }

            if (version.Text.IndexOfAny(new[] { '[', '(', ',', '*' }) >= 0)
            {
                var what = version.Text.Contains('*') ? "floats" : "is a range";
                setup = setup.Reporting(Error(version.Token.Span, $"A package's version is one exact version, as in '8.0.0', so every build compiles the examples against the same assemblies; '{version.Text}' {what}"));
            }
            else if (!PackageVersionPattern.IsMatch(version.Text))
            {
                setup = setup.Reporting(Error(version.Token.Span, $"'{version.Text}' isn't a package version; give one exact version, as in '8.0.0' or '9.0.0-preview.1'"));
            }

            return setup with { Packages = setup.Packages.Add(new BoundPackage(id.Text, version.Text, package.Node.Span)) };
        }

        /// <summary>The setup read so far: the preludes and their names, the target, the frameworks, the packages, and their problems.</summary>
        private sealed record Setup(ImmutableArray<BoundPrelude> Preludes, ImmutableHashSet<string> PreludeNames, NosfyGrammar.TargetSyntax? Target, ImmutableArray<BoundFramework> Frameworks, ImmutableArray<BoundPackage> Packages, ImmutableArray<Problem> Problems)
        {
            public static readonly Setup Empty = new Setup(ImmutableArray<BoundPrelude>.Empty, ImmutableHashSet<string>.Empty, null, ImmutableArray<BoundFramework>.Empty, ImmutableArray<BoundPackage>.Empty, ImmutableArray<Problem>.Empty);

            public Setup Reporting(Problem problem) => this with { Problems = Problems.Add(problem) };
        }

        /// <summary>Identifiers joined by dots, as in Contoso.Stubs.</summary>
        private static bool IsAssemblyName(string name) =>
            name.Split('.').All(part =>
                part.Length > 0 &&
                (char.IsLetter(part[0]) || part[0] == '_') &&
                part.All(c => char.IsLetterOrDigit(c) || c == '_'));
    }
}
