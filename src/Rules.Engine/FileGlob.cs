using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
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
        public bool Matches(string fileName, string name)
        {
            var regex = new StringBuilder("^");
            foreach (var c in _pattern.Replace(NamePlaceholder, "\0"))
            {
                regex.Append(c switch
                {
                    '\0' => Regex.Escape(name),
                    '*' => ".*",
                    '?' => ".",
                    _ => Regex.Escape(c.ToString()),
                });
            }

            return Regex.IsMatch(fileName, regex.Append('$').ToString(), RegexOptions.CultureInvariant);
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
