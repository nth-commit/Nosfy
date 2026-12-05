using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Binding;
using Nosfy.ExampleRunner;

namespace Nosfy.Compiler.Tests
{
    /// <summary>How the example runner restores `package` items and remembers them.</summary>
    public sealed class PackageRestoreTests : IDisposable
    {
        private static readonly BoundPackage Clocks = new BoundPackage("Contoso.Clocks", "1.0.0", default(TextSpan));
        private static readonly BoundPackage Modern = new BoundPackage("Contoso.Modern", "1.0.0", default(TextSpan));

        /// <summary>A cache folder of the test's own, under the test feed, whose nuget.config it finds.</summary>
        private readonly string _folder = Path.Combine(TestPackages.Root, "runs", Guid.NewGuid().ToString("N"));

        [Fact]
        public async Task Restore_gives_the_compile_assemblies_of_a_package_and_its_dependencies()
        {
            var result = await new PackageRestore(_folder).ResolveAsync("netstandard2.0", new[] { Clocks });

            Assert.Empty(result.Errors);
            Assert.True(result.Restored);
            Assert.Equal(
                new[] { "Contoso.Clocks.Abstractions.dll", "Contoso.Clocks.dll" },
                result.Paths.Select(Path.GetFileName).OrderBy(p => p, StringComparer.Ordinal));
        }

        [Fact]
        public async Task A_later_run_reads_the_remembered_assemblies_and_restores_nothing()
        {
            var first = await new PackageRestore(_folder).ResolveAsync("netstandard2.0", new[] { Clocks });
            var second = await new PackageRestore(_folder).ResolveAsync("netstandard2.0", new[] { Clocks });

            Assert.True(first.Restored);
            Assert.Empty(second.Errors);
            Assert.False(second.Restored);
            Assert.Equal(first.Paths.ToArray(), second.Paths.ToArray());
        }

        [Fact]
        public async Task Packages_share_a_restore_whatever_their_order_and_case()
        {
            var first = await new PackageRestore(_folder).ResolveAsync("net8.0", new[] { Clocks, Modern });
            var second = await new PackageRestore(_folder).ResolveAsync("net8.0", new[] { Modern with { Id = "contoso.modern" }, Clocks });

            Assert.Empty(first.Errors);
            Assert.False(second.Restored);
            Assert.Single(Directory.GetDirectories(_folder));
        }

        [Fact]
        public async Task Calls_in_one_run_share_a_restore()
        {
            var restore = new PackageRestore(_folder);

            var tasks = Enumerable.Range(0, 4).Select(_ => restore.ResolveAsync("netstandard2.0", new[] { Clocks })).ToList();
            await Task.WhenAll(tasks);

            Assert.Single(tasks.Distinct());
        }

        [Fact]
        public async Task A_failed_restore_is_not_remembered()
        {
            var missing = new BoundPackage("Contoso.Missing", "1.0.0", default(TextSpan));

            var result = await new PackageRestore(_folder).ResolveAsync("netstandard2.0", new[] { missing });

            Assert.Equal("NU1101", Assert.Single(result.Errors).Id);
            Assert.Empty(Directory.GetFiles(_folder, "references.txt", SearchOption.AllDirectories));
        }

        [Fact]
        public async Task A_package_without_assemblies_for_the_target_is_reported()
        {
            var result = await new PackageRestore(_folder).ResolveAsync("netstandard2.0", new[] { Modern });

            Assert.Equal("NU1202", Assert.Single(result.Errors).Id);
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
