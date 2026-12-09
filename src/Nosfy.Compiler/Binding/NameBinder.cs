using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds the facets of a declaration's name, which join into one name test, and the globs of
    /// `file=`.
    /// </summary>
    internal static class NameBinder
    {
        /// <summary>A facet's key: prefix, suffix, word or capitalization.</summary>
        public static Token FacetKey(NosfyGrammar.FacetSyntax facet) => FirstToken(facet.Node);

        /// <summary>The strings of a prefix, suffix or word facet; empty for a capitalization.</summary>
        private static List<Token> Values(NosfyGrammar.FacetSyntax facet) => facet.Choice?.Value switch
        {
            NosfyGrammar.PrefixFacetSyntax prefix => Strings(prefix.Literals),
            NosfyGrammar.SuffixFacetSyntax suffix => Strings(suffix.Literals),
            NosfyGrammar.WordFacetSyntax word => Strings(word.Literals),
            _ => new List<Token>(),
        };

        private static List<Token> Strings(NosfyGrammar.LiteralsSyntax? literals) =>
            literals?.Strings.Select(s => s.Token).ToList() ?? new List<Token>();

        /// <summary>A style's Nosfy.Engine.NameCase member name.</summary>
        private static string CaseName(NosfyGrammar.Capitalization style) => style switch
        {
            NosfyGrammar.Capitalization.PascalCase => "Pascal",
            NosfyGrammar.Capitalization.CamelCase => "Camel",
            NosfyGrammar.Capitalization.AllUpper => "UpperSnake",
            NosfyGrammar.Capitalization.AllLower => "LowerSnake",
            _ => "FirstWordUpper",
        };

        /// <summary>A name's facets, as one test: a prefix, a suffix, a capitalization and a word, each at most once.</summary>
        public static Bound<BoundNameShape> BindNameShape(IReadOnlyList<NosfyGrammar.FacetSyntax> facets)
        {
            // Each key counts once: the first of a key is the name's, and each facet reports what is wrong with it.
            var firsts = facets.GroupBy(facet => FacetKey(facet).Text).ToDictionary(key => key.Key, key => key.First());
            var problems = facets.Select(facet => FacetProblem(facet, firsts[FacetKey(facet).Text] != facet)).OfType<Problem>().ToList();
            if (problems.Count > 0)
            {
                return Fail<BoundNameShape>(problems);
            }

            ImmutableArray<string> Of(string key) =>
                firsts.TryGetValue(key, out var facet) ? Values(facet).Select(v => v.Text).ToImmutableArray() : ImmutableArray<string>.Empty;

            var cases = firsts.TryGetValue("capitalization", out var capitalization) && capitalization.Choice?.Value is NosfyGrammar.CapitalizationFacetSyntax styles
                ? styles.Capitalizations.Select(CaseName).Distinct().ToImmutableArray()
                : ImmutableArray<string>.Empty;
            return Bound<BoundNameShape>.Of(new BoundNameShape(Of("prefix"), Of("suffix"), cases, Of("word")));
        }

        /// <summary>What is wrong with a facet: a second facet of its key, or an empty string.</summary>
        private static Problem? FacetProblem(NosfyGrammar.FacetSyntax facet, bool again)
        {
            var key = FacetKey(facet).Text;
            if (again)
            {
                return Error(facet.Node.Span, $"A name has one '{key}=', and this is its second; give the alternatives in one, separated by '|', as in '{key}={(key == "capitalization" ? "pascal_case|camel_case" : "\"A\"|\"B\"")}'");
            }

            return Values(facet).Where(v => v.Text.Length == 0).Select(v => (Token?)v).FirstOrDefault() is { } empty
                ? Error(empty.Span, key == "word"
                    ? "A word has at least one letter or digit; give the word to look for"
                    : $"An empty {key} holds for every name; give the text it must have")
                : null;
        }

        /// <summary>
        /// A file glob matches a document's name without its directories, and holds no
        /// placeholder but {name}. `{{` and `}}` write a brace.
        /// </summary>
        public static Bound<string> BindFileGlob(NosfyGrammar.StringToken token)
        {
            var glob = token.Text;
            var unknown = System.Text.RegularExpressions.Regex.Matches(glob.Replace("{{", "").Replace("}}", ""), @"\{([^}]*)\}")
                .Cast<System.Text.RegularExpressions.Match>()
                .FirstOrDefault(match => match.Groups[1].Value != "name");
            return glob.Length == 0 ? Fail<string>(Error(token.Span, "A file glob needs a file name to match, as in \"{name}.cs\""))
                : glob.IndexOfAny(new[] { '/', '\\' }) >= 0 ? Fail<string>(Error(token.Span, "A file glob matches a document's file name, and directories aren't compared; leave out the directories"))
                : unknown != null ? Fail<string>(Error(token.Span, $"Unknown placeholder '{unknown.Value}' in a file glob; use {{name}}, the type's simple name"))
                : Bound<string>.Of(glob);
        }

        /// <summary>A name's facets as written, as in `prefix="Is"|"Has" capitalization=pascal_case`, for messages.</summary>
        public static string Describe(IEnumerable<NosfyGrammar.FacetSyntax> facets) => string.Join(" ", facets.Select(Describe));

        private static string Describe(NosfyGrammar.FacetSyntax facet)
        {
            var key = FacetKey(facet).Text;
            if (facet.Choice?.Value is NosfyGrammar.CapitalizationFacetSyntax styles)
            {
                return $"{key}={string.Join("|", styles.Capitalizations.Select(Style))}";
            }

            return $"{key}={string.Join("|", Values(facet).Select(v => $"\"{v.Text}\""))}";
        }

        private static string Style(NosfyGrammar.Capitalization style) => style switch
        {
            NosfyGrammar.Capitalization.PascalCase => "pascal_case",
            NosfyGrammar.Capitalization.CamelCase => "camel_case",
            NosfyGrammar.Capitalization.AllUpper => "all_upper",
            NosfyGrammar.Capitalization.AllLower => "all_lower",
            _ => "first_word_upper",
        };
    }
}
