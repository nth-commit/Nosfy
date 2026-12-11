using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Nosfy.ExampleRunner;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// A NuGet feed of its own for the tests' `package` items, so they restore without the network.
    /// Under the temporary folder it holds:
    /// <list type="bullet">
    /// <item>nuget.config, which clears every other source and keeps restored packages beside it;</item>
    /// <item>feed/, with Contoso.Clocks 1.0.0, which depends on Contoso.Clocks.Abstractions 1.0.0,
    /// Contoso.Modern 1.0.0, which has assemblies for net8.0 only, and Contoso.Bridge 1.0.0, a
    /// netstandard2.0 package that depends on Contoso.Modern, and Contoso.Data 11.0.1, which has
    /// assemblies for net11.0 only, as Microsoft.EntityFrameworkCore 11.0.1 does;</item>
    /// <item>cache/, the <see cref="Restore"/>'s cache directory.</item>
    /// </list>
    /// The folder's name carries <see cref="Revision"/>: change it when the packages change, since
    /// NuGet never reads a package version again once it has restored it.
    /// </summary>
    internal static class TestPackages
    {
        private const string Revision = "3";

        private static readonly Lazy<string> RootFolder = new Lazy<string>(Create);

        public static string Root => RootFolder.Value;

        /// <summary>Restores into the feed's cache folder.</summary>
        public static PackageRestore Restore => new PackageRestore(Path.Combine(Root, "cache"));

        private static string Create()
        {
            var root = Path.Combine(Path.GetTempPath(), "Nosfy.Tests", "packages-" + Revision);
            var feed = Path.Combine(root, "feed");
            Directory.CreateDirectory(feed);
            File.WriteAllText(Path.Combine(root, "nuget.config"), """
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <config>
                    <add key="globalPackagesFolder" value="global" />
                  </config>
                  <packageSources>
                    <clear />
                    <add key="local" value="feed" />
                  </packageSources>
                  <packageSourceMapping>
                    <clear />
                  </packageSourceMapping>
                  <fallbackPackageFolders>
                    <clear />
                  </fallbackPackageFolders>
                </configuration>
                """);

            var abstractions = Compile("Contoso.Clocks.Abstractions", "netstandard2.0", """
                namespace Contoso.Clocks
                {
                    public interface IClock
                    {
                        System.DateTime Now { get; }
                    }
                }
                """);
            var clocks = Compile("Contoso.Clocks", "netstandard2.0", """
                namespace Contoso.Clocks
                {
                    public sealed class SystemClock : IClock
                    {
                        public static readonly SystemClock Instance = new SystemClock();

                        public System.DateTime Now => System.DateTime.Now;
                    }
                }
                """, abstractions);
            var modern = Compile("Contoso.Modern", "net8.0", """
                namespace Contoso.Modern
                {
                    public static class Clock
                    {
                        public static System.TimeProvider Time => System.TimeProvider.System;
                    }
                }
                """);

            Pack(feed, "Contoso.Clocks.Abstractions", "1.0.0", "netstandard2.0", abstractions);
            Pack(feed, "Contoso.Clocks", "1.0.0", "netstandard2.0", clocks, ("Contoso.Clocks.Abstractions", "1.0.0"));
            var bridge = Compile("Contoso.Bridge", "netstandard2.0", """
                namespace Contoso.Bridge
                {
                    public static class Marker
                    {
                    }
                }
                """);
            Pack(feed, "Contoso.Modern", "1.0.0", "net8.0", modern);
            Pack(feed, "Contoso.Bridge", "1.0.0", "netstandard2.0", bridge, ("Contoso.Modern", "1.0.0"));
            var data = Compile("Contoso.Data", "net11.0", """
                namespace Contoso.Data
                {
                    public sealed class Query<T>
                    {
                        public System.Collections.Generic.List<T> ToList() => new System.Collections.Generic.List<T>();

                        public System.Threading.Tasks.Task<System.Collections.Generic.List<T>> ToListAsync() => System.Threading.Tasks.Task.FromResult(ToList());
                    }
                }
                """);
            Pack(feed, "Contoso.Data", "11.0.1", "net11.0", data);
            return root;
        }

        private static byte[] Compile(string name, string target, string code, params byte[][] references)
        {
            var compilation = CSharpCompilation.Create(
                name,
                new[] { CSharpSyntaxTree.ParseText(code) },
                ReferenceAssemblies.For(target).Concat(references.Select(r => MetadataReference.CreateFromImage(r))),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var stream = new MemoryStream();
            var result = compilation.Emit(stream);
            if (!result.Success)
            {
                throw new InvalidOperationException($"{name} doesn't compile: {string.Join("; ", result.Diagnostics)}");
            }

            return stream.ToArray();
        }

        private static void Pack(string feed, string id, string version, string target, byte[] assembly, params (string Id, string Version)[] dependencies)
        {
            var path = Path.Combine(feed, $"{id}.{version}.nupkg");
            if (File.Exists(path))
            {
                return;
            }

            var group = string.Concat(dependencies.Select(d => $"""<dependency id="{d.Id}" version="{d.Version}" />"""));
            var nuspec = $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>{id}</id>
                    <version>{version}</version>
                    <authors>Nosfy tests</authors>
                    <description>A package for Nosfy's tests.</description>
                    <dependencies>
                      <group targetFramework="{target}">{group}</group>
                    </dependencies>
                  </metadata>
                </package>
                """;

            // Written whole, then moved, so a test run that stops halfway leaves no broken package.
            var temporary = path + "." + Guid.NewGuid().ToString("N");
            using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                Add(zip, $"{id}.nuspec", Encoding.UTF8.GetBytes(nuspec));
                Add(zip, $"lib/{target}/{id}.dll", assembly);
            }

            File.Move(temporary, path, overwrite: true);
        }

        private static void Add(ZipArchive zip, string name, byte[] content)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(content, 0, content.Length);
        }
    }
}
