using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Nosfy.Compiler.Binding;

namespace Nosfy.ExampleRunner
{
    /// <summary>A problem restoring a file's packages.</summary>
    /// <param name="Id">NuGet's ID for it, such as NU1101, or NOSFY012 when restore failed without one.</param>
    public sealed record PackageError(string Id, string Message);

    /// <param name="Paths">The compile assemblies of the packages and their dependencies.</param>
    /// <param name="Restored">Whether this run restored them; false when they came from an earlier run's list.</param>
    public sealed record PackageResolution(ImmutableArray<string> Paths, ImmutableArray<PackageError> Errors, bool Restored);

    /// <summary>
    /// Restores a rules file's `package` items for its target, in this process, with a resolver:
    /// by default NuGet's own restore (<see cref="NuGetRestore"/>), where nuget.config, feeds,
    /// credential providers and the global packages folder work as in a build. Each target and
    /// set of packages restores once: the compile assemblies' paths are kept in a folder of their
    /// own under the cache directory, and later runs read that list without loading NuGet.
    /// </summary>
    public sealed class PackageRestore
    {
        /// <summary>NOSFY012: restore failed and gave no NuGet error to report.</summary>
        public const string FailureId = "NOSFY012";

        private const string ListFile = "references.txt";

        private readonly string _cacheDirectory;
        private readonly IPackageResolver _resolver;
        private readonly ConcurrentDictionary<string, Lazy<Task<PackageResolution>>> _resolved =
            new ConcurrentDictionary<string, Lazy<Task<PackageResolution>>>();

        /// <param name="cacheDirectory">
        /// Where the lists of assemblies go. A build passes a folder under the rules project's
        /// obj/. NuGet looks for nuget.config from there up.
        /// </param>
        /// <param name="resolver">What finds the assemblies; by default NuGet's restore with nuget.config's feeds.</param>
        public PackageRestore(string cacheDirectory, IPackageResolver? resolver = null)
        {
            _cacheDirectory = Path.GetFullPath(cacheDirectory);
            _resolver = resolver ?? new NuGetRestore();
        }

        /// <summary>Under the system's temporary folder, for a runner started without one.</summary>
        public static string DefaultCacheDirectory => Path.Combine(Path.GetTempPath(), "Nosfy", "packages");

        /// <summary>
        /// The compile assemblies of <paramref name="packages"/> for <paramref name="target"/>,
        /// restoring them if no earlier run has. Calls for the same target and packages share
        /// one restore, so a caller can start several at once and wait for each when it needs it.
        /// </summary>
        public Task<PackageResolution> ResolveAsync(string target, IReadOnlyCollection<BoundPackage> packages)
        {
            if (packages.Count == 0)
            {
                return Task.FromResult(new PackageResolution(ImmutableArray<string>.Empty, ImmutableArray<PackageError>.Empty, Restored: false));
            }

            var key = Key(target, packages);
            var list = packages.ToList();
            return _resolved.GetOrAdd(key, _ => new Lazy<Task<PackageResolution>>(() => Task.Run(() => ResolveUncachedAsync(target, list, Path.Combine(_cacheDirectory, key))))).Value;
        }

        /// <summary>A short hash of the target and the packages, sorted, so a reordered list shares a folder.</summary>
        private static string Key(string target, IEnumerable<BoundPackage> packages)
        {
            var text = target + "\n" + string.Join("\n", packages
                .Select(p => p.Id.ToLowerInvariant() + "/" + p.Version.ToLowerInvariant())
                .OrderBy(p => p, StringComparer.Ordinal));
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
            return string.Concat(hash.Take(8).Select(b => b.ToString("x2")));
        }

        private async Task<PackageResolution> ResolveUncachedAsync(string target, IReadOnlyList<BoundPackage> packages, string directory)
        {
            var list = Path.Combine(directory, ListFile);
            if (File.Exists(list))
            {
                var cached = File.ReadAllLines(list).Where(l => l.Length > 0).ToImmutableArray();
                if (cached.All(File.Exists))
                {
                    return new PackageResolution(cached, ImmutableArray<PackageError>.Empty, Restored: false);
                }
            }

            Directory.CreateDirectory(directory);

            // NuGet's restore assemblies load here, the first time a run has something to restore.
            var result = await _resolver.ResolveAsync(target, packages, directory);
            if (result.Errors.IsEmpty)
            {
                // Written whole, then moved, so a run that stops halfway leaves no partial list.
                var temporary = list + "." + Guid.NewGuid().ToString("N");
                File.WriteAllLines(temporary, result.Paths);
                File.Move(temporary, list, overwrite: true);
            }

            return result;
        }
    }
}
