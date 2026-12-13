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
        /// <summary>
        /// A facet of a name, from a filter, as in <c>name_suffix="Async"</c>, or from the verb's
        /// line, as in <c>name_suffix "Async"</c>.
        /// </summary>
        /// <param name="Key">The key's token: name, name_prefix, name_suffix, name_word or name_case.</param>
        /// <param name="Strings">The strings of every key but name_case.</param>
        /// <param name="Styles">The styles of name_case.</param>
        /// <param name="Filter">Whether it is a filter, written with '='.</param>
        public sealed record Facet(Token Key, NosfyGrammar.Node Node, IReadOnlyList<Token> Strings, IReadOnlyList<NosfyGrammar.Capitalization> Styles, bool Filter)
        {
            public string Name => Key.Text;
        }

        public static Facet Of(NosfyGrammar.FacetSyntax facet) => facet.Choice?.Value switch
        {
            NosfyGrammar.NameCaseFacetSyntax styles => new Facet(FirstToken(facet.Node), facet.Node, new List<Token>(), styles.Capitalizations?.Capitalizations ?? new List<NosfyGrammar.Capitalization>(), true),
            NosfyGrammar.NameFacetSyntax name => new Facet(FirstToken(facet.Node), facet.Node, Strings(name.Literals), new List<NosfyGrammar.Capitalization>(), true),
            NosfyGrammar.NamePrefixFacetSyntax prefix => new Facet(FirstToken(facet.Node), facet.Node, Strings(prefix.Literals), new List<NosfyGrammar.Capitalization>(), true),
            NosfyGrammar.NameSuffixFacetSyntax suffix => new Facet(FirstToken(facet.Node), facet.Node, Strings(suffix.Literals), new List<NosfyGrammar.Capitalization>(), true),
            NosfyGrammar.NameWordFacetSyntax word => new Facet(FirstToken(facet.Node), facet.Node, Strings(word.Literals), new List<NosfyGrammar.Capitalization>(), true),
            _ => new Facet(FirstToken(facet.Node), facet.Node, new List<Token>(), new List<NosfyGrammar.Capitalization>(), true),
        };

        public static Facet Of(NosfyGrammar.NameSubjectSyntax subject) => subject.Choice?.Value switch
        {
            NosfyGrammar.NameCaseNameSubjectSyntax styles => new Facet(FirstToken(subject.Node), subject.Node, new List<Token>(), styles.Capitalizations?.Capitalizations ?? new List<NosfyGrammar.Capitalization>(), false),
            NosfyGrammar.NameNameSubjectSyntax name => new Facet(FirstToken(subject.Node), subject.Node, Strings(name.Literals), new List<NosfyGrammar.Capitalization>(), false),
            NosfyGrammar.NamePrefixNameSubjectSyntax prefix => new Facet(FirstToken(subject.Node), subject.Node, Strings(prefix.Literals), new List<NosfyGrammar.Capitalization>(), false),
            NosfyGrammar.NameSuffixNameSubjectSyntax suffix => new Facet(FirstToken(subject.Node), subject.Node, Strings(suffix.Literals), new List<NosfyGrammar.Capitalization>(), false),
            NosfyGrammar.NameWordNameSubjectSyntax word => new Facet(FirstToken(subject.Node), subject.Node, Strings(word.Literals), new List<NosfyGrammar.Capitalization>(), false),
            _ => new Facet(FirstToken(subject.Node), subject.Node, new List<Token>(), new List<NosfyGrammar.Capitalization>(), false),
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

        /// <summary>A name's facets, as one test: a whole name, a prefix, a suffix, a case and a word, each at most once.</summary>
        public static Bound<BoundNameShape> BindNameShape(IReadOnlyList<Facet> facets)
        {
            // Each key counts once: the first of a key is the name's, and each facet reports what is wrong with it.
            var firsts = facets.GroupBy(facet => facet.Name).ToDictionary(key => key.Key, key => key.First());
            var problems = facets.Select(facet => FacetProblem(facet, firsts[facet.Name] != facet)).OfType<Problem>().ToList();
            if (problems.Count > 0)
            {
                return Fail<BoundNameShape>(problems);
            }

            ImmutableArray<string> Of(string key) =>
                firsts.TryGetValue(key, out var facet) ? facet.Strings.Select(v => v.Text).ToImmutableArray() : ImmutableArray<string>.Empty;

            var cases = firsts.TryGetValue("name_case", out var styles)
                ? styles.Styles.Select(CaseName).Distinct().ToImmutableArray()
                : ImmutableArray<string>.Empty;
            return Bound<BoundNameShape>.Of(new BoundNameShape(Of("name_prefix"), Of("name_suffix"), cases, Of("name_word"), Of("name")));
        }

        /// <summary>What is wrong with a facet: a second facet of its key, or an empty string.</summary>
        private static Problem? FacetProblem(Facet facet, bool again)
        {
            var key = facet.Name;
            if (again)
            {
                var between = facet.Filter ? "=" : " ";
                return Error(facet.Node.Span, $"A name has one '{key}', and this is its second; give the alternatives in one, separated by '|', as in '{key}{between}{(key == "name_case" ? "pascal_case|camel_case" : "\"A\"|\"B\"")}'");
            }

            return facet.Strings.Where(v => v.Text.Length == 0).Select(v => (Token?)v).FirstOrDefault() is { } empty
                ? Error(empty.Span, key switch
                {
                    "name_word" => "A word has at least one letter or digit; give the word to look for",
                    "name" => "A name has at least one character; give the name to look for",
                    _ => $"An empty {key.Substring("name_".Length)} holds for every name; give the text it must have",
                })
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

        /// <summary>A name's facets as written, as in `name_prefix="Is"|"Has" name_case=pascal_case`, for messages.</summary>
        public static string Describe(IEnumerable<Facet> facets) => string.Join(" ", facets.Select(Describe));

        private static string Describe(Facet facet)
        {
            var between = facet.Filter ? "=" : " ";
            return facet.Name == "name_case"
                ? $"{facet.Name}{between}{string.Join("|", facet.Styles.Select(Style))}"
                : $"{facet.Name}{between}{string.Join("|", facet.Strings.Select(v => $"\"{v.Text}\""))}";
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
