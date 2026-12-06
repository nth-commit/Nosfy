using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;
using Problem = Nosfy.Compiler.Language.NosfyGrammar.Problem;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds the tests of a declaration's name, which join into one name, and the globs of
    /// `file`.
    /// </summary>
    internal static class NameBinder
    {
        /// <summary>A name test's keyword: prefix, suffix, case or word.</summary>
        public static Token NameKeyword(NosfyGrammar.NameTestSyntax test) => Keyword(test.Node);

        /// <summary>The strings of a prefix, suffix or word test, or the case keyword of a case test.</summary>
        private static List<Token> NameValues(NosfyGrammar.NameTestSyntax test) => test.Choice switch
        {
            NosfyGrammar.PrefixNameTestSyntax prefix => Strings(prefix.StringSet),
            NosfyGrammar.SuffixNameTestSyntax suffix => Strings(suffix.StringSet),
            NosfyGrammar.WordNameTestSyntax word => Strings(word.StringSet),
            NosfyGrammar.CaseNameTestSyntax => test.Node.First(NosfyGrammar.Kind.Case) is { } @case ? new List<Token> { Keyword(@case) } : new List<Token>(),
            null => new List<Token>(),
        };

        private static List<Token> Strings(NosfyGrammar.StringSetSyntax? set) =>
            set?.Strings.Select(s => s.Token).ToList() ?? new List<Token>();

        /// <summary>Name tests side by side, as one test: a prefix, a suffix, a case and a word, each at most once.</summary>
        public static NosfyGrammar.Bound<BoundNameShape> BindNameShape(IReadOnlyList<NosfyGrammar.NameTestSyntax> tests)
        {
            // Each kind of test counts once: the first of a kind is the name's, and each test reports what is wrong with it.
            var firsts = tests.GroupBy(test => NameKeyword(test).Text).ToDictionary(kind => kind.Key, kind => kind.First());
            var problems = tests.Select(test => NameTestProblem(test, firsts[NameKeyword(test).Text] != test)).OfType<Problem>().ToList();
            if (problems.Count > 0)
            {
                return Fail<BoundNameShape>(problems);
            }

            ImmutableArray<string> Values(string kind) =>
                firsts.TryGetValue(kind, out var test) ? NameValues(test).Select(v => v.Text).ToImmutableArray() : ImmutableArray<string>.Empty;

            var @case = firsts.TryGetValue("case", out var caseTest) && NameValues(caseTest) is { Count: > 0 } caseValues
                ? caseValues[0].Text switch
                {
                    "pascal" => "Pascal",
                    "camel" => "Camel",
                    "upper_snake" => "UpperSnake",
                    _ => "LowerSnake",
                }
                : "None";
            return NosfyGrammar.Bound<BoundNameShape>.Of(new BoundNameShape(Values("prefix"), Values("suffix"), @case, Values("word")));
        }

        /// <summary>What is wrong with a name test: a second test of its kind, or an empty string.</summary>
        private static Problem? NameTestProblem(NosfyGrammar.NameTestSyntax test, bool again)
        {
            var kind = NameKeyword(test).Text;
            if (again)
            {
                return Error(test.Node.Span, kind == "case"
                    ? "A name has one case, and this is its second 'case'"
                    : $"A name has one '{kind}' test, and this is its second; give the alternatives in one, as in '{kind} (\"A\" or \"B\")'");
            }

            return kind != "case" && NameValues(test).Where(v => v.Text.Length == 0).Select(v => (Token?)v).FirstOrDefault() is { } empty
                ? Error(empty.Span, kind == "word"
                    ? "A word has at least one letter or digit; give the word to look for"
                    : $"An empty {kind} holds for every name; give the text it must have")
                : null;
        }

        /// <summary>
        /// A file glob matches a document's name without its directories, and holds no
        /// placeholder but {name}.
        /// </summary>
        public static NosfyGrammar.Bound<string> BindFileGlob(NosfyGrammar.FilePrimarySyntax file)
        {
            if (file.String is not { } token)
            {
                return NosfyGrammar.Bound<string>.Failed;
            }

            var glob = token.Text;
            var unknown = System.Text.RegularExpressions.Regex.Matches(glob, @"\{([^}]*)\}")
                .Cast<System.Text.RegularExpressions.Match>()
                .FirstOrDefault(match => match.Groups[1].Value != "name");
            return glob.Length == 0 ? Fail<string>(Error(token.Span, "A file glob needs a file name to match, as in \"{name}.cs\""))
                : glob.IndexOfAny(new[] { '/', '\\' }) >= 0 ? Fail<string>(Error(token.Span, "A file glob matches a document's file name, and directories aren't compared; leave out the directories"))
                : unknown != null ? Fail<string>(Error(token.Span, $"Unknown placeholder '{unknown.Value}' in a file glob; use {{name}}, the symbol's simple name"))
                : NosfyGrammar.Bound<string>.Of(glob);
        }

        /// <summary>A name test as written, as in `prefix ("Is" or "Has")`, for messages.</summary>
        public static string Describe(NosfyGrammar.NameTestSyntax test)
        {
            var keyword = NameKeyword(test).Text;
            if (keyword == "case")
            {
                return $"case {NameValues(test).Select(v => v.Text).FirstOrDefault()}";
            }

            var values = NameValues(test).Select(v => $"\"{v.Text}\"").ToList();
            return values.Count == 1 ? $"{keyword} {values[0]}" : $"{keyword} ({string.Join(" or ", values)})";
        }
    }
}
