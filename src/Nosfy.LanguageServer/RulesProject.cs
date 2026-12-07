using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Nosfy.LanguageServer
{
    /// <summary>
    /// The C# files and RootNamespace of the rules project a rules file on disk sits in, for a run
    /// from an editor, whose client gives the server only the language's documents.
    /// </summary>
    internal static class RulesProject
    {
        /// <summary>
        /// The project is the nearest folder, from the file's own up to the repository's root,
        /// with a .csproj file: its .cs files are those under it, outside bin, obj and the folders
        /// of other projects. With no project, they are the .cs files beside the rules file, and
        /// there is no RootNamespace. A file that isn't on disk, as in a browser, has none.
        /// </summary>
        public static (ImmutableArray<RuleSetBuild.CSharpFile> Files, string? RootNamespace) Find(string path)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (folder == null || !Directory.Exists(folder))
            {
                return (ImmutableArray<RuleSetBuild.CSharpFile>.Empty, null);
            }

            for (var directory = new DirectoryInfo(folder); directory != null; directory = directory.Parent)
            {
                if (directory.EnumerateFiles("*.csproj").OrderBy(f => f.Name, StringComparer.Ordinal).FirstOrDefault() is { } project)
                {
                    return (Read(SourcesUnder(directory)), RootNamespaceOf(project));
                }

                if (Directory.Exists(Path.Combine(directory.FullName, ".git")) || File.Exists(Path.Combine(directory.FullName, ".git")))
                {
                    break;
                }
            }

            return (Read(new DirectoryInfo(folder).EnumerateFiles("*.cs")), null);
        }

        private static IEnumerable<FileInfo> SourcesUnder(DirectoryInfo project)
        {
            var pending = new Stack<DirectoryInfo>();
            pending.Push(project);
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                foreach (var file in directory.EnumerateFiles("*.cs"))
                {
                    yield return file;
                }

                foreach (var child in directory.EnumerateDirectories())
                {
                    if (child.Name is not ("bin" or "obj") && !child.Name.StartsWith(".", StringComparison.Ordinal) && !child.EnumerateFiles("*.csproj").Any())
                    {
                        pending.Push(child);
                    }
                }
            }
        }

        private static ImmutableArray<RuleSetBuild.CSharpFile> Read(IEnumerable<FileInfo> files) => files
            .OrderBy(f => f.FullName, StringComparer.Ordinal)
            .Select(f => new RuleSetBuild.CSharpFile(f.FullName, File.ReadAllText(f.FullName)))
            .ToImmutableArray();

        /// <summary>The project's RootNamespace property, or else its name, as MSBuild defaults it.</summary>
        private static string RootNamespaceOf(FileInfo project)
        {
            try
            {
                var set = XDocument.Load(project.FullName).Descendants()
                    .Where(e => e.Name.LocalName == "RootNamespace")
                    .Select(e => e.Value.Trim())
                    .FirstOrDefault(v => v.Length > 0 && !v.Contains("$("));
                if (set != null)
                {
                    return set;
                }
            }
            catch (System.Xml.XmlException)
            {
            }

            return Path.GetFileNameWithoutExtension(project.Name);
        }
    }
}
