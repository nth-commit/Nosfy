using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis.Host;
using Microsoft.CodeAnalysis.Host.Mef;
using Nosfy.ExampleRunner;

namespace Nosfy.LanguageServer
{
    /// <summary>
    /// What the server does differently in each place it runs. The composition roots choose:
    /// <see cref="Program"/> takes <see cref="Editor"/>, and Nosfy.Playground takes <see cref="Browser"/>.
    /// </summary>
    public sealed class NosfyHost
    {
        private NosfyHost(
            Func<PackageFeed, IPackageResolver> clientPackages,
            Func<HostServices> fixWorkspace,
            Func<string, (ImmutableArray<RuleSetBuild.CSharpFile> Files, string? RootNamespace)> rulesProject)
        {
            ClientPackages = clientPackages;
            FixWorkspace = fixWorkspace;
            RulesProject = rulesProject;
        }

        /// <summary>
        /// A process of its own, as an editor starts it, on a machine with a disk and NuGet:
        /// NuGet's restore reads the packages a client downloads, and a run reads the rules
        /// project's C# files from disk when the client has none open.
        /// </summary>
        public static NosfyHost Editor { get; } = new(
            feed => new NuGetRestore(feed),
            () => MefHostServices.DefaultHost,
            LanguageServer.RulesProject.Find);

        /// <summary>
        /// A browser's Web Worker, as the playground runs it. NuGet's restore can't run there, so
        /// the feed picks the assemblies itself. A fix's workspace has services that name no
        /// storage location (see <see cref="FixWorkspaceHost"/>). A run takes the rules project's
        /// C# files only from the client, since a browser's files aren't the project's.
        /// </summary>
        public static NosfyHost Browser { get; } = new(
            feed => feed,
            FixWorkspaceHost.Create,
            _ => (ImmutableArray<RuleSetBuild.CSharpFile>.Empty, null));

        /// <summary>What resolves the packages that a client with <see cref="NosfyLanguage.ClientPackages"/> downloads.</summary>
        internal Func<PackageFeed, IPackageResolver> ClientPackages { get; }

        /// <summary>The services of the workspace a run's fixes run in, made at the first run.</summary>
        internal Func<HostServices> FixWorkspace { get; }

        /// <summary>The C# files and RootNamespace of a rules file's project, by the file's path, for a run whose client has no C# files open.</summary>
        internal Func<string, (ImmutableArray<RuleSetBuild.CSharpFile> Files, string? RootNamespace)> RulesProject { get; }
    }
}
