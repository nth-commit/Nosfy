using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NuGet.Commands;
using NuGet.Common;
using NuGet.Configuration;
using NuGet.Credentials;
using NuGet.Frameworks;
using NuGet.LibraryModel;
using NuGet.ProjectModel;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using Nosfy.Compiler.Binding;

namespace Nosfy.ExampleRunner
{
    /// <summary>
    /// One restore with NuGet's libraries, as `dotnet restore` runs it for a project with only
    /// these package references, but without MSBuild: the request is built here, and nothing is
    /// written beside it. The packages themselves still land in the global packages folder.
    /// Kept apart from <see cref="PackageRestore"/> so a run that only reads remembered lists
    /// never loads NuGet.
    /// </summary>
    internal static class NuGetRestore
    {
        private static int _credentialsSetUp;

        public static async Task<PackageResolution> RestoreAsync(string target, IReadOnlyList<BoundPackage> packages, string directory)
        {
            try
            {
                return await RestoreCoreAsync(target, packages, directory);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A broken nuget.config, a folder that can't be written, a feed that throws.
                return Failed($"Restoring the packages failed: {e.GetBaseException().Message}");
            }
        }

        private static async Task<PackageResolution> RestoreCoreAsync(string target, IReadOnlyList<BoundPackage> packages, string directory)
        {
            var settings = Settings.LoadDefaultSettings(directory);
            var framework = NuGetFramework.Parse(target);
            var globalPackages = SettingsUtility.GetGlobalPackagesFolder(settings);
            var logger = NullLogger.Instance;

            // Feeds that need a credential provider (Azure Artifacts, GitHub) work as in a
            // non-interactive build: the provider may use what it has, and never prompts.
            if (Interlocked.Exchange(ref _credentialsSetUp, 1) == 0)
            {
                DefaultCredentialServiceUtility.SetupDefaultCredentialService(logger, nonInteractive: true);
            }

            var project = Path.Combine(directory, "Packages.csproj");
            var spec = new PackageSpec(new[]
            {
                new TargetFrameworkInformation
                {
                    FrameworkName = framework,
                    TargetAlias = target,
                    Dependencies = packages.Select(p => new LibraryDependency
                    {
                        LibraryRange = new LibraryRange(p.Id, VersionRange.Parse($"[{p.Version}]"), LibraryDependencyTarget.Package),
                    }).ToImmutableArray(),
                },
            })
            {
                Name = "Packages",
                FilePath = project,
                RestoreMetadata = new ProjectRestoreMetadata
                {
                    ProjectUniqueName = project,
                    ProjectName = "Packages",
                    ProjectPath = project,
                    ProjectStyle = ProjectStyle.PackageReference,
                    OutputPath = Path.Combine(directory, "obj"),
                    PackagesPath = globalPackages,
                    Sources = SettingsUtility.GetEnabledSources(settings).ToList(),
                    ConfigFilePaths = settings.GetConfigFilePaths().ToList(),
                    FallbackFolders = SettingsUtility.GetFallbackPackageFolders(settings).ToList(),
                    OriginalTargetFrameworks = new List<string> { target },
                    TargetFrameworks = new List<ProjectRestoreMetadataFrameworkInfo> { new ProjectRestoreMetadataFrameworkInfo(framework) { TargetAlias = target } },
                    CacheFilePath = Path.Combine(directory, "obj", "project.nuget.cache"),

                    // Examples don't ship, so their packages' advisories would only slow the restore.
                    RestoreAuditProperties = new RestoreAuditProperties { EnableAudit = bool.FalseString },
                },
            };

            var graph = new DependencyGraphSpec();
            graph.AddProject(spec);
            graph.AddRestore(project);

            using var cache = new SourceCacheContext();
            var restoreArgs = new RestoreArgs
            {
                CacheContext = cache,
                Log = logger,
                GlobalPackagesFolder = globalPackages,
                AllowNoOp = false,
            };
            var provider = new DependencyGraphSpecRequestProvider(new RestoreCommandProvidersCache(), graph);
            var requests = await provider.CreateRequests(restoreArgs);

            // Without commit: the lock file stays in memory, since only its paths are wanted.
            var result = (await RestoreRunner.RunWithoutCommit(requests, restoreArgs)).Single().Result;

            var errors = result.LogMessages
                .Where(m => m.Level == LogLevel.Error)
                .Select(m => new PackageError(m.Code == NuGetLogCode.Undefined ? PackageRestore.FailureId : m.Code.ToString(), m.Message))
                .Distinct()
                .ToImmutableArray();
            if (!errors.IsEmpty || !result.Success)
            {
                return errors.IsEmpty
                    ? Failed("Restoring the packages failed, and NuGet gave no reason")
                    : new PackageResolution(ImmutableArray<string>.Empty, errors, Restored: true);
            }

            var lockFile = result.LockFile;
            var paths = lockFile.GetTarget(framework, runtimeIdentifier: null).Libraries
                .Where(library => library.Type == LibraryType.Package)
                .SelectMany(library =>
                {
                    var folder = Path.Combine(globalPackages, lockFile.GetLibrary(library.Name, library.Version).Path);
                    return library.CompileTimeAssemblies
                        .Where(item => item.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        .Select(item => Path.GetFullPath(Path.Combine(folder, item.Path)));
                })
                .Distinct(StringComparer.Ordinal)
                .ToImmutableArray();
            return new PackageResolution(paths, ImmutableArray<PackageError>.Empty, Restored: true);
        }

        private static PackageResolution Failed(string message) =>
            new PackageResolution(ImmutableArray<string>.Empty, ImmutableArray.Create(new PackageError(PackageRestore.FailureId, message)), Restored: true);
    }
}
