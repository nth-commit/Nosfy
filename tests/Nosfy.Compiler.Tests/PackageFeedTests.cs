using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Binding;
using Nosfy.ExampleRunner;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// A restore whose packages something else downloads, as an editor's client does: the feed
    /// asks for each package and its dependencies, and the restore reads nothing else.
    /// </summary>
    public sealed class PackageFeedTests : IDisposable
    {
        private static readonly BoundPackage Clocks = new BoundPackage("Contoso.Clocks", "1.0.0", default(TextSpan));

        private readonly string _folder = Path.Combine(TestPackages.Root, "runs", Guid.NewGuid().ToString("N"));
        private readonly ConcurrentQueue<string> _asked = new ConcurrentQueue<string>();

        [Fact]
        public async Task A_feed_asks_for_each_package_and_its_dependencies_and_restores_from_them()
        {
            var feed = Feed();

            var result = await new PackageRestore(Path.Combine(_folder, "lists"), new NuGetRestore(feed)).ResolveAsync("netstandard2.0", new[] { Clocks });

            Assert.Empty(result.Errors);
            Assert.Equal(new[] { "download Contoso.Clocks 1.0.0", "download Contoso.Clocks.Abstractions 1.0.0" }, _asked);
            Assert.Equal(
                new[] { "Contoso.Clocks.Abstractions.dll", "Contoso.Clocks.dll" },
                result.Paths.Select(Path.GetFileName).OrderBy(p => p, StringComparer.Ordinal));
            Assert.All(result.Paths, path => Assert.StartsWith(feed.PackagesFolder, path));
        }

        [Fact]
        public async Task A_package_the_feed_lacks_is_nugets_error()
        {
            var missing = new BoundPackage("Contoso.Missing", "1.0.0", default(TextSpan));

            var result = await new PackageRestore(Path.Combine(_folder, "lists"), new NuGetRestore(Feed())).ResolveAsync("netstandard2.0", new[] { missing });

            Assert.Equal("NU1101", Assert.Single(result.Errors).Id);
            Assert.Contains("download Contoso.Missing 1.0.0", _asked);
        }

        [Fact]
        public async Task Without_nugets_restore_the_feed_picks_the_assemblies_itself()
        {
            var feed = Feed();

            var result = await new PackageRestore(Path.Combine(_folder, "lists"), feed).ResolveAsync("netstandard2.0", new[] { Clocks });

            Assert.Empty(result.Errors);
            Assert.Equal(
                new[] { "Contoso.Clocks.Abstractions.dll", "Contoso.Clocks.dll" },
                result.Paths.Select(Path.GetFileName).OrderBy(p => p, StringComparer.Ordinal));
            Assert.All(result.Paths, path => Assert.True(File.Exists(path) && path.StartsWith(feed.PackagesFolder, StringComparison.Ordinal), path));
        }

        [Fact]
        public async Task Without_nugets_restore_a_package_the_feed_lacks_is_still_nugets_error()
        {
            var missing = new BoundPackage("Contoso.Missing", "1.0.0", default(TextSpan));

            var result = await new PackageRestore(Path.Combine(_folder, "lists"), Feed()).ResolveAsync("netstandard2.0", new[] { missing });

            Assert.Equal("NU1101", Assert.Single(result.Errors).Id);
        }

        [Fact]
        public async Task Without_nugets_restore_a_package_without_assemblies_for_the_target_is_nugets_error_too()
        {
            var modern = new BoundPackage("Contoso.Modern", "1.0.0", default(TextSpan));

            var own = await new PackageRestore(Path.Combine(_folder, "own"), Feed()).ResolveAsync("netstandard2.0", new[] { modern });
            var nuget = await new PackageRestore(Path.Combine(_folder, "nuget"), new NuGetRestore(Feed())).ResolveAsync("netstandard2.0", new[] { modern });

            Assert.Equal(Assert.Single(nuget.Errors), Assert.Single(own.Errors));
            Assert.Equal(
                "Package Contoso.Modern 1.0.0 is not compatible with netstandard2.0 (.NETStandard,Version=v2.0). Package Contoso.Modern 1.0.0 supports: net8.0 (.NETCoreApp,Version=v8.0)",
                own.Errors[0].Message);
            Assert.Empty(own.Paths);
        }

        [Fact]
        public async Task Without_nugets_restore_a_dependency_without_assemblies_for_the_target_is_an_error()
        {
            var bridge = new BoundPackage("Contoso.Bridge", "1.0.0", default(TextSpan));

            var result = await new PackageRestore(Path.Combine(_folder, "lists"), Feed()).ResolveAsync("netstandard2.0", new[] { bridge });

            var error = Assert.Single(result.Errors);
            Assert.Equal("NU1202", error.Id);
            Assert.StartsWith("Package Contoso.Modern 1.0.0 is not compatible with netstandard2.0", error.Message);
        }

        [Fact]
        public async Task Without_nugets_restore_a_package_for_an_older_framework_fits_a_newer_target()
        {
            var result = await new PackageRestore(Path.Combine(_folder, "lists"), Feed()).ResolveAsync("net8.0", new[] { Clocks });

            Assert.Empty(result.Errors);
            Assert.Equal(2, result.Paths.Length);
        }

        /// <summary>A feed of the packages in the tests' own feed folder, which notes what it was asked.</summary>
        private PackageFeed Feed() => new PackageFeed(_folder, new TestSource(_asked));

        private sealed class TestSource : IPackageSource
        {
            private readonly ConcurrentQueue<string> _asked;

            public TestSource(ConcurrentQueue<string> asked) => _asked = asked;

            public Task<byte[]?> DownloadAsync(string id, string version)
            {
                _asked.Enqueue($"download {id} {version}");
                var file = Directory.GetFiles(Path.Combine(TestPackages.Root, "feed"), "*.nupkg")
                    .FirstOrDefault(f => string.Equals(Path.GetFileName(f), $"{id}.{version}.nupkg", StringComparison.OrdinalIgnoreCase));
                return Task.FromResult(file == null ? null : File.ReadAllBytes(file));
            }

            public Task<IReadOnlyList<string>> VersionsAsync(string id)
            {
                _asked.Enqueue($"versions {id}");
                return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            }
        }

        public void Dispose()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
    }
}
