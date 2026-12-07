using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Versioning;
using Nosfy.Compiler.Binding;

namespace Nosfy.ExampleRunner
{
    /// <summary>
    /// Packages that something else downloads, such as an editor's client: a restore with a feed
    /// reads no feed in nuget.config. Before each restore the feed walks the packages'
    /// dependencies for the target and asks for each package it lacks. The packages go in a
    /// local folder, which the restore reads as its only source, into a packages folder of its own.
    /// </summary>
    public sealed class PackageFeed : IPackageResolver
    {
        private readonly IPackageSource _source;

        /// <param name="directory">Where the feed keeps the packages it was given, and what the restore unpacks.</param>
        /// <param name="source">Where each package comes from.</param>
        public PackageFeed(string directory, IPackageSource source)
        {
            Folder = Path.Combine(Path.GetFullPath(directory), "feed");
            PackagesFolder = Path.Combine(Path.GetFullPath(directory), "packages");
            _source = source;
        }

        /// <summary>The .nupkg files, as a local feed: one <c>id.version.nupkg</c> per package.</summary>
        public string Folder { get; }

        /// <summary>The restore's global packages folder.</summary>
        public string PackagesFolder { get; }

        /// <summary>
        /// Puts in <see cref="Folder"/> each package the restore may need: the packages, then each
        /// dependency of the target's nearest group, at the lowest version its range allows, as
        /// NuGet picks it. When a range allows none of the versions the feed has for an ID, the
        /// feed gets that range's lowest too, so the restore can choose between them. What the
        /// feed misses, the restore reports with NuGet's own errors.
        /// </summary>
        public async Task FillAsync(string target, IReadOnlyList<BoundPackage> packages) => await WalkAsync(target, packages);

        /// <summary>
        /// The compile assemblies of the packages and their dependencies for
        /// <paramref name="target"/>, read from the packages themselves, without NuGet's restore,
        /// for a host that can't run it, such as a browser. It fills the folder as
        /// <see cref="FillAsync"/> does and takes the highest version it got of each ID. From each
        /// package it takes the <c>ref</c> folder nearest the target, else the <c>lib</c> one, and
        /// unpacks those assemblies into <see cref="PackagesFolder"/>; it writes nothing in
        /// <paramref name="directory"/>. A package it can't get, and a package with assets for
        /// other frameworks but none for the target, are errors with NuGet's IDs and messages. It
        /// doesn't check that the versions agree, as a restore does.
        /// </summary>
        public async Task<PackageResolution> ResolveAsync(string target, IReadOnlyList<BoundPackage> packages, string directory)
        {
            var framework = NuGetFramework.Parse(target);
            var walk = await WalkAsync(target, packages);
            var errors = walk.Missing
                .Select(m => m.Known
                    ? new PackageError("NU1102", $"Unable to find package {m.Id} with version {m.Range.PrettyPrint()}")
                    : new PackageError("NU1101", $"Unable to find package {m.Id}. No packages exist with this id in the client's feed."))
                .Distinct()
                .ToImmutableArray();
            if (!errors.IsEmpty)
            {
                return new PackageResolution(ImmutableArray<string>.Empty, errors, Restored: true);
            }

            var chosen = walk.Have.Select(h => (Id: h.Key, Package: h.Value.OrderByDescending(g => g.Version).First())).ToList();
            errors = chosen
                .Select(c => Incompatible(c.Id, c.Package.Version, c.Package.Path, framework))
                .OfType<PackageError>()
                .ToImmutableArray();
            if (!errors.IsEmpty)
            {
                return new PackageResolution(ImmutableArray<string>.Empty, errors, Restored: true);
            }

            var paths = ImmutableArray.CreateBuilder<string>();
            foreach (var (id, (version, nupkg)) in chosen)
            {
                var folder = Path.Combine(PackagesFolder, id.ToLowerInvariant(), version.ToNormalizedString().ToLowerInvariant());
                using var reader = new PackageArchiveReader(nupkg);
                var group = NuGetFrameworkUtility.GetNearest(reader.GetItems("ref"), framework, g => g.TargetFramework)
                    ?? NuGetFrameworkUtility.GetNearest(reader.GetReferenceItems(), framework, g => g.TargetFramework);
                foreach (var item in group?.Items.Where(i => i.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) ?? Enumerable.Empty<string>())
                {
                    var path = Path.GetFullPath(Path.Combine(folder, item));
                    if (!File.Exists(path))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        var temporary = path + "." + Guid.NewGuid().ToString("N");
                        using (var source = reader.GetStream(item))
                        using (var file = File.Create(temporary))
                        {
                            await source.CopyToAsync(file);
                        }

                        File.Move(temporary, path, overwrite: true);
                    }

                    paths.Add(path);
                }
            }

            return new PackageResolution(paths.ToImmutable(), ImmutableArray<PackageError>.Empty, Restored: true);
        }

        /// <summary>
        /// NU1202, as NuGet's restore gives it, when the package has assets for some frameworks
        /// in <c>lib</c>, <c>ref</c> or <c>build</c> and none of them fits <paramref name="framework"/>;
        /// null when one fits or the package has none, as a package of dependencies alone.
        /// </summary>
        private static PackageError? Incompatible(string id, NuGetVersion version, string nupkg, NuGetFramework framework)
        {
            using var reader = new PackageArchiveReader(nupkg);
            var supported = reader.GetItems("ref")
                .Concat(reader.GetReferenceItems())
                .Concat(reader.GetBuildItems())
                .Where(g => g.Items.Any())
                .Select(g => g.TargetFramework)
                .Distinct()
                .ToList();
            if (supported.Count == 0 || supported.Any(f => DefaultCompatibilityProvider.Instance.IsCompatible(framework, f)))
            {
                return null;
            }

            var package = $"{id} {version.ToNormalizedString()}";
            var names = supported
                .OrderBy(f => f.GetShortFolderName(), StringComparer.Ordinal)
                .Select(f => $"{f.GetShortFolderName()} ({f.DotNetFrameworkName})")
                .ToList();
            var supports = names.Count == 1 ? $" {names[0]}" : string.Concat(names.Select(n => $"{Environment.NewLine}  - {n}"));
            return new PackageError("NU1202", $"Package {package} is not compatible with {framework.GetShortFolderName()} ({framework.DotNetFrameworkName}). Package {package} supports:{supports}");
        }

        /// <summary>The walk <see cref="FillAsync"/> describes: what it got of each ID, and what it couldn't get.</summary>
        private async Task<(Dictionary<string, List<(NuGetVersion Version, string Path)>> Have, List<(string Id, VersionRange Range, bool Known)> Missing)> WalkAsync(string target, IReadOnlyList<BoundPackage> packages)
        {
            Directory.CreateDirectory(Folder);
            var framework = NuGetFramework.Parse(target);
            var have = new Dictionary<string, List<(NuGetVersion Version, string Path)>>(StringComparer.OrdinalIgnoreCase);
            var missing = new List<(string Id, VersionRange Range, bool Known)>();
            var queue = new Queue<(string Id, VersionRange Range)>(packages.Select(p => (p.Id, VersionRange.Parse($"[{p.Version}]"))));
            while (queue.Count > 0)
            {
                var (id, range) = queue.Dequeue();
                if (have.TryGetValue(id, out var versions) && versions.Any(v => range.Satisfies(v.Version)))
                {
                    continue;
                }

                var (got, known) = await GetAsync(id, range);
                if (got is not { } found)
                {
                    missing.Add((id, range, known));
                    continue;
                }

                (have.TryGetValue(id, out versions) ? versions : have[id] = new List<(NuGetVersion, string)>()).Add(found);
                using var reader = new PackageArchiveReader(found.Path);
                var group = NuGetFrameworkUtility.GetNearest(reader.GetPackageDependencies(), framework, g => g.TargetFramework);
                foreach (var dependency in group?.Packages ?? Enumerable.Empty<NuGet.Packaging.Core.PackageDependency>())
                {
                    queue.Enqueue((dependency.Id, dependency.VersionRange));
                }
            }

            return (have, missing);
        }

        /// <summary>
        /// The package at the lowest version in <paramref name="range"/>, from the folder or else
        /// asked for; null when there is none, with whether the ID has any versions at all.
        /// </summary>
        private async Task<((NuGetVersion Version, string Path)? Package, bool Known)> GetAsync(string id, VersionRange range)
        {
            if (range.HasLowerBound && range.IsMinInclusive && await GetAsync(id, range.MinVersion!) is { } lowest)
            {
                return ((range.MinVersion!, lowest), true);
            }

            var listed = (await _source.VersionsAsync(id)).Select(v => NuGetVersion.TryParse(v, out var version) ? version : null).OfType<NuGetVersion>().ToList();
            return range.FindBestMatch(listed) is { } best && await GetAsync(id, best) is { } path ? ((best, path), true) : (null, listed.Count > 0);
        }

        private async Task<string?> GetAsync(string id, NuGetVersion version)
        {
            var path = Path.Combine(Folder, $"{id.ToLowerInvariant()}.{version.ToNormalizedString().ToLowerInvariant()}.nupkg");
            if (File.Exists(path))
            {
                return path;
            }

            if (await _source.DownloadAsync(id, version.ToNormalizedString()) is not { } bytes)
            {
                return null;
            }

            // Written whole, then moved, so a restore never reads half a package.
            var temporary = path + "." + Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
            return path;
        }
    }
}
