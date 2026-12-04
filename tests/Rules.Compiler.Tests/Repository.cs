using System;
using System.IO;

namespace Rules.Compiler.Tests
{
    internal static class Repository
    {
        /// <summary>The repository root: the nearest folder above the test binaries holding global.json.</summary>
        public static string Root { get; } = FindRoot();

        public static string Path(string relative) => System.IO.Path.Combine(Root, relative);

        public static string Read(string relative) => File.ReadAllText(Path(relative));

        private static string FindRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(System.IO.Path.Combine(dir.FullName, "global.json")))
                {
                    return dir.FullName;
                }
            }

            throw new InvalidOperationException("Couldn't find the repository root (global.json).");
        }
    }
}
