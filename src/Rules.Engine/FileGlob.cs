using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Rules.Engine
{
    /// <summary>
    /// `file "G"`: a glob over the name of a document, without its directories. `*` stands for any
    /// run of characters and `?` for one; {name} stands for the symbol's simple name, without
    /// generic arity. Names compare ordinally, case included.
    /// </summary>
    public sealed class FileGlob
    {
        private const string NamePlaceholder = "{name}";

        private readonly string _pattern;

        public FileGlob(string pattern) => _pattern = pattern;

        /// <summary>Whether a document's file name matches, for a symbol named <paramref name="name"/>.</summary>
        public bool Matches(string fileName, string name) => Matches(_pattern.Replace(NamePlaceholder, "\0"), 0, fileName, 0, name);

        /// <summary>
        /// Whether <paramref name="pattern"/> from <paramref name="p"/> matches <paramref name="text"/>
        /// from <paramref name="t"/>. In the pattern, "\0" stands for <paramref name="name"/>, taken
        /// literally.
        /// </summary>
        private static bool Matches(string pattern, int p, string text, int t, string name)
        {
            while (p < pattern.Length)
            {
                switch (pattern[p])
                {
                    case '*':
                        // The rest of the pattern, after a run of any length.
                        for (var next = t; next <= text.Length; next++)
                        {
                            if (Matches(pattern, p + 1, text, next, name))
                            {
                                return true;
                            }
                        }

                        return false;
                    case '?':
                        if (t == text.Length)
                        {
                            return false;
                        }

                        t++;
                        break;
                    case '\0':
                        if (text.Length - t < name.Length || string.CompareOrdinal(text, t, name, 0, name.Length) != 0)
                        {
                            return false;
                        }

                        t += name.Length;
                        break;
                    default:
                        if (t == text.Length || text[t] != pattern[p])
                        {
                            return false;
                        }

                        t++;
                        break;
                }

                p++;
            }

            return t == text.Length;
        }

        /// <summary>The file name that matches, for a pattern without wildcards: {name} filled in.</summary>
        public string Expected(string name) => _pattern.Replace(NamePlaceholder, name);

        /// <summary>The name of the document that holds <paramref name="tree"/>; null when it has none.</summary>
        public static string? FileName(SyntaxTree tree) =>
            string.IsNullOrEmpty(tree.FilePath) ? null : Path.GetFileName(tree.FilePath);

        /// <summary>Whether any declaration of the symbol is in a document whose name matches.</summary>
        public bool AnyDeclarationMatches(ISymbol symbol) =>
            symbol.DeclaringSyntaxReferences.Any(r => FileName(r.SyntaxTree) is { } file && Matches(file, symbol.Name));
    }
}
