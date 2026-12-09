using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Host;
using MiniDsl.LanguageServer;
using DslClient = MiniDsl.LanguageServer.Server.DslClient;

namespace Nosfy.LanguageServer.Tests
{
    /// <summary>
    /// Nosfy's run: the file's analyzer, built in memory, and its examples checked against it, as
    /// the build's example run checks them.
    /// </summary>
    public class RunTests
    {
        private const string Rule =
            "namespace Contoso version 1\n" +
            "\n" +
            "rule TIME001 \"Use UTC\"\n" +
            "    forbid reference System.DateTime.Now\n" +
            "\n" +
            "    example ```\n" +
            "        class C { System.DateTime D() => System.DateTime.[|Now|]; }\n" +
            "        ```\n" +
            "\n" +
            "    nonexample ```\n" +
            "        class C { System.DateTime D() => System.DateTime.UtcNow; }\n" +
            "        ```\n";

        [Fact]
        public async Task Runs_the_examples()
        {
            var result = await RunAsync(Rule);

            Assert.Equal("2 passed, 0 failed.", result.Output);
            Assert.True(result.Succeeded);
        }

        [Fact]
        public async Task A_failing_example_fails_the_run_at_its_line()
        {
            var result = await RunAsync(Rule.Replace("System.DateTime.UtcNow", "System.DateTime.Now"));

            Assert.Equal(
                "1 passed, 1 failed.\n\nLine 10: NOSFY010: TIME001 nonexample: expected no TIME001, but it was reported: (1,50) TIME001 Use UTC",
                result.Output);
            Assert.False(result.Succeeded);
        }

        [Fact]
        public async Task A_file_with_problems_doesnt_run()
        {
            var result = await RunAsync("namespace Contoso version 1\n\nrule TIME001 \"Use UTC\"\n    forbid reference Nowhere\n");

            Assert.StartsWith("The rules file has problems, so it can't run.\nLine 4: NOSFY003: ", result.Output);
            Assert.False(result.Succeeded);
        }

        [Fact]
        public async Task A_file_with_custom_methods_doesnt_run_without_csharp()
        {
            var result = await RunAsync("namespace Contoso version 1\n\nrule TIME001 \"Use UTC\"\n    forbid\n        reference method\n            custom IsLegacy\n");

            Assert.StartsWith(
                "The file calls `custom` methods, which a rules project defines in C#, and the run has no C# files, so it can't run.\nLine 6: NOSFY003: 'custom IsLegacy' calls a static method IsLegacy",
                result.Output);
            Assert.False(result.Succeeded);
        }

        [Fact]
        public async Task Runs_with_the_open_csharp_files()
        {
            var result = await RunAsync(Sample("Architecture.nosfy"), "/playground/Architecture.nosfy", new OpenFile("/playground/Architecture.cs", "csharp", Sample("Architecture.cs")));

            Assert.Matches(@"^\d+ passed, 0 failed\.$", result.Output);
            Assert.True(result.Succeeded);
        }

        [Fact]
        public async Task Runs_with_the_csharp_files_beside_the_rules_file()
        {
            var result = await RunAsync(Sample("Architecture.nosfy"), Path.Combine(Root, "samples", "Architecture.nosfy"));

            Assert.Matches(@"^\d+ passed, 0 failed\.$", result.Output);
            Assert.True(result.Succeeded);
        }

        [Fact]
        public async Task Csharp_files_without_the_custom_methods_dont_run()
        {
            var result = await RunAsync(Sample("Architecture.nosfy"), "/playground/Architecture.nosfy", new OpenFile("/playground/Other.cs", "csharp", "namespace Contoso { partial class Architecture { } }"));

            Assert.StartsWith("The file's `custom` methods don't match its C# files (Other.cs), so it can't run.\nLine 225: NOSFY003: ", result.Output);
            Assert.False(result.Succeeded);
        }

        [Fact]
        public async Task A_csharp_error_gives_its_file_and_line()
        {
            var csharp = Sample("Architecture.cs").Replace("var root = await", "var root = awaitt");

            var result = await RunAsync(Sample("Architecture.nosfy"), "/playground/Architecture.nosfy", new OpenFile("/playground/Architecture.cs", "csharp", csharp));

            Assert.StartsWith("The rule set's C# doesn't compile, so it can't run.\nArchitecture.cs line 22: CS", result.Output);
            Assert.False(result.Succeeded);
        }

        [Fact]
        public async Task Runs_a_rename_fix()
        {
            var result = await RunAsync(
                "namespace Contoso version 1\n" +
                "\n" +
                "rule STYLE001 \"Interfaces start with I\"\n" +
                "    message \"Interface {declaration} should be named {expected}\"\n" +
                "\n" +
                "    require prefix=\"I\" capitalization=pascal_case\n" +
                "        on interface\n" +
                "\n" +
                "    fix \"Rename to {expected}\"\n" +
                "        example ```\n" +
                "            public interface [|Orders|] { }\n" +
                "            class C { Orders O; }\n" +
                "            ```\n" +
                "        becomes ```\n" +
                "            public interface IOrders { }\n" +
                "            class C { IOrders O; }\n" +
                "            ```\n");

            Assert.Equal("1 passed, 0 failed.", result.Output);
            Assert.True(result.Succeeded);
        }

        [Fact]
        public void The_fix_workspace_configures_no_storage()
        {
            using var workspace = new AdhocWorkspace(FixWorkspaceHost.Create());
            var configuration = typeof(Workspace).Assembly.GetType("Microsoft.CodeAnalysis.Host.IPersistentStorageConfiguration", throwOnError: true)!;

            // Roslyn's own configuration reads the process's file name, which a browser doesn't have.
            var service = typeof(HostWorkspaceServices).GetMethod(nameof(HostWorkspaceServices.GetService))!.MakeGenericMethod(configuration).Invoke(workspace.Services, null);

            Assert.IsAssignableFrom<DispatchProxy>(service);
            Assert.Null(configuration.GetMethod("TryGetStorageLocation")!.Invoke(service, new object?[] { null }));
        }

        private static Task<RunResult> RunAsync(string text) => RunAsync(text, "/playground/Rules.nosfy");

        private static Task<RunResult> RunAsync(string text, string path, params OpenFile[] others) =>
            NosfyLanguage.Create(NosfyHost.Editor).Run!(new RunRequest(path, text, DslClient.None) { OtherFiles = others.ToImmutableArray() }, CancellationToken.None);

        private static readonly string Root = FindRoot(AppContext.BaseDirectory);

        private static string FindRoot(string folder) =>
            File.Exists(Path.Combine(folder, "Nosfy.slnx")) ? folder : FindRoot(Path.GetDirectoryName(folder.TrimEnd(Path.DirectorySeparatorChar)) ?? throw new InvalidOperationException("No Nosfy.slnx above the tests"));

        private static string Sample(string name) => File.ReadAllText(Path.Combine(Root, "samples", name));
    }
}
