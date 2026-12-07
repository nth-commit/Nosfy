using System.Collections.Generic;
using System.Threading.Tasks;
using Nosfy.Compiler.Binding;

namespace Nosfy.ExampleRunner
{
    /// <summary>
    /// Finds the compile assemblies of a file's packages for its target. <see cref="PackageRestore"/>
    /// remembers what a resolver found, so each target and set of packages resolves once. There
    /// are two: <see cref="NuGetRestore"/>, NuGet's own restore, and <see cref="PackageFeed"/>,
    /// which reads the packages itself, for a host where NuGet's restore can't run, such as a browser.
    /// </summary>
    public interface IPackageResolver
    {
        /// <param name="directory">A folder for this target and set of packages alone, which the resolver may write in.</param>
        Task<PackageResolution> ResolveAsync(string target, IReadOnlyList<BoundPackage> packages, string directory);
    }

    /// <summary>
    /// Where a <see cref="PackageFeed"/> gets each package, such as an editor's client that
    /// downloads them for the server.
    /// </summary>
    public interface IPackageSource
    {
        /// <summary>A package's .nupkg by ID and version; null when there is none.</summary>
        Task<byte[]?> DownloadAsync(string id, string version);

        /// <summary>The versions of a package by ID; empty when there is none.</summary>
        Task<IReadOnlyList<string>> VersionsAsync(string id);
    }
}
