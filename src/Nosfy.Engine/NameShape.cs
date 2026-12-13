using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Nosfy.Engine
{
    /// <summary>A style a `name_case=` name test checks.</summary>
    public enum NameCase
    {
        /// <summary>No `name_case=` test.</summary>
        None,

        /// <summary>`pascal_case`: OrderService.</summary>
        Pascal,

        /// <summary>`camel_case`: orderService.</summary>
        Camel,

        /// <summary>`all_upper`: ORDER_SERVICE, words in capitals joined by underscores.</summary>
        UpperSnake,

        /// <summary>`all_lower`: order_service, words in small letters joined by underscores.</summary>
        LowerSnake,

        /// <summary>`first_word_upper`: Orderservice, a capital and then small letters and digits.</summary>
        FirstWordUpper,
    }

    /// <summary>
    /// A declaration's name tests, joined: `name=`, `name_prefix=`, `name_suffix=`, `name_case=`
    /// and `name_word=`, each at most once. The prefix and suffix are removed before the case is
    /// checked, so `name_prefix="I" name_case=pascal_case` accepts IRepository and rejects Item.
    /// </summary>
    public sealed class NameShape
    {
        /// <param name="prefixes">The prefix's alternatives; empty for no `prefix` test.</param>
        /// <param name="suffixes">The suffix's alternatives; empty for no `suffix` test.</param>
        /// <param name="cases">The capitalization's alternatives; empty for no `name_case=` test.</param>
        /// <param name="words">The word's alternatives; empty for no `word` test.</param>
        /// <param name="names">The whole name's alternatives; empty for no `name` test.</param>
        public NameShape(string[] prefixes, string[] suffixes, NameCase[] cases, string[] words, string[]? names = null)
        {
            Names = names ?? new string[0];
            Prefixes = prefixes;
            Suffixes = suffixes;
            Cases = cases;
            Words = words;
        }

        public string[] Prefixes { get; }

        public string[] Suffixes { get; }

        public NameCase[] Cases { get; }

        /// <summary>The style a name is recased to: the first of <see cref="Cases"/>; None for no test.</summary>
        private NameCase Case => Cases.Length > 0 ? Cases[0] : NameCase.None;

        public string[] Words { get; }

        /// <summary>The whole name's alternatives, compared ordinally; empty for no `name` test.</summary>
        public string[] Names { get; }

        /// <summary>Whether <paramref name="name"/> passes every test.</summary>
        public bool Matches(string name)
        {
            if (Names.Length > 0 && System.Array.IndexOf(Names, name) < 0)
            {
                return false;
            }

            if (Words.Length > 0 && !Split(name).Any(word => Words.Contains(word.Text)))
            {
                return false;
            }

            foreach (var prefix in Prefixes.Length > 0 ? Prefixes : new[] { "" })
            {
                foreach (var suffix in Suffixes.Length > 0 ? Suffixes : new[] { "" })
                {
                    if (name.Length >= prefix.Length + suffix.Length
                        && name.StartsWith(prefix, System.StringComparison.Ordinal)
                        && name.EndsWith(suffix, System.StringComparison.Ordinal)
                        && HasAnyCase(name.Substring(prefix.Length, name.Length - prefix.Length - suffix.Length)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// The name that would pass the prefix, suffix and case tests: the name's words, recased,
        /// with the prefix and suffix added when missing. MAX_RETRIES gives MaxRetries under
        /// `case pascal`; count gives _count under `prefix "_" case camel`. Of a test's
        /// alternatives, the name keeps the one it already has, or else takes the first.
        /// </summary>
        public string Expected(string name)
        {
            var (prefix, rest, suffix) = Parts(name, Prefixes, Suffixes);
            prefix ??= Prefixes.Length > 0 ? Prefixes[0] : "";
            suffix ??= Suffixes.Length > 0 ? Suffixes[0] : "";
            return prefix + Recase(rest, Case, keepAcronyms: rest.Any(char.IsLower)) + suffix;
        }

        /// <summary>
        /// The names that would pass the prefix, suffix and case tests: <see cref="Expected"/>
        /// first, then the name with each other alternative of the prefix and suffix.
        /// </summary>
        public IEnumerable<string> Alternatives(string name)
        {
            yield return Expected(name);
            var (_, rest, _) = Parts(name, Prefixes, Suffixes);
            var recased = Recase(rest, Case, keepAcronyms: rest.Any(char.IsLower));
            foreach (var prefix in Prefixes.Length > 0 ? Prefixes : new[] { "" })
            {
                foreach (var suffix in Suffixes.Length > 0 ? Suffixes : new[] { "" })
                {
                    yield return prefix + recased + suffix;
                }
            }
        }

        /// <summary>The name without the prefix and suffix it holds, for `forbid prefix` and `forbid suffix`: IRepository gives Repository under `prefix "I"`.</summary>
        public string WithoutAffixes(string name)
        {
            var (_, rest, _) = Parts(name, Prefixes, Suffixes, held: false);
            return rest;
        }

        /// <summary>
        /// The prefix and suffix the name holds, the longest of each, and what lies between; null
        /// for a test the name doesn't pass. <paramref name="held"/> asks that an affix be a part
        /// of the name's own (see <see cref="Strips"/>); otherwise it only has to start or end it.
        /// </summary>
        private static (string? Prefix, string Middle, string? Suffix) Parts(string name, string[] prefixes, string[] suffixes, bool held = true)
        {
            bool Has(string affix, bool atStart) => held
                ? Strips(name, affix, atStart)
                : affix.Length > 0 && (atStart ? name.StartsWith(affix, System.StringComparison.Ordinal) : name.EndsWith(affix, System.StringComparison.Ordinal));

            var prefix = prefixes.Where(p => Has(p, atStart: true)).OrderByDescending(p => p.Length).FirstOrDefault();
            var suffix = suffixes.Where(s => Has(s, atStart: false)).OrderByDescending(s => s.Length).FirstOrDefault();
            if (prefix != null && suffix != null && prefix.Length + suffix.Length > name.Length)
            {
                suffix = null;
            }

            var start = prefix?.Length ?? 0;
            var end = suffix?.Length ?? 0;
            return (prefix, name.Substring(start, name.Length - start - end), suffix);
        }

        /// <summary>
        /// Whether a name that starts (or ends) with <paramref name="affix"/> holds it as a part of
        /// its own, so that the expected name replaces it: Item doesn't hold the prefix "I", since
        /// "tem" is no word, but I_Item and IItem do.
        /// </summary>
        private static bool Strips(string name, string affix, bool atStart)
        {
            if (affix.Length == 0 || name.Length < affix.Length
                || !(atStart ? name.StartsWith(affix, System.StringComparison.Ordinal) : name.EndsWith(affix, System.StringComparison.Ordinal)))
            {
                return false;
            }

            var cut = atStart ? affix.Length : name.Length - affix.Length;
            if (cut == 0 || cut == name.Length || !char.IsLetterOrDigit(affix[atStart ? affix.Length - 1 : 0]))
            {
                return true;
            }

            var next = atStart ? name[cut] : name[cut - 1];
            return !char.IsLetterOrDigit(next) || Split(name).Any(word => word.Start == cut);
        }

        /// <summary>A word of a name, and where it starts.</summary>
        public readonly struct Word
        {
            public Word(string text, int start)
            {
                Text = text;
                Start = start;
            }

            public string Text { get; }

            public int Start { get; }
        }

        /// <summary>
        /// A name's words: it splits at underscores and other characters that are not letters or
        /// digits, around runs of digits, and where the case changes. OrderManagerFactory gives
        /// Order, Manager, Factory; MAX_RETRIES gives MAX, RETRIES; IOStream gives IO, Stream.
        /// </summary>
        public static IReadOnlyList<Word> Split(string name)
        {
            var words = new List<Word>();
            var start = -1;
            for (var i = 0; i <= name.Length; i++)
            {
                var c = i < name.Length ? name[i] : '\0';
                if (start >= 0 && (i == name.Length || StartsWord(name, i)))
                {
                    words.Add(new Word(name.Substring(start, i - start), start));
                    start = -1;
                }

                if (i < name.Length && char.IsLetterOrDigit(c) && start < 0)
                {
                    start = i;
                }
            }

            return words;
        }

        /// <summary>Whether a word ends before position <paramref name="i"/>.</summary>
        private static bool StartsWord(string name, int i)
        {
            var c = name[i];
            var previous = name[i - 1];
            if (!char.IsLetterOrDigit(c) || !char.IsLetterOrDigit(previous))
            {
                return true;
            }

            if (char.IsDigit(c) != char.IsDigit(previous))
            {
                return true;
            }

            if (char.IsUpper(c) && char.IsLower(previous))
            {
                return true;
            }

            // The last capital of a run starts the next word: HTTPClient gives HTTP, Client.
            return char.IsUpper(c) && char.IsUpper(previous) && i + 1 < name.Length && char.IsLower(name[i + 1]);
        }

        private bool HasAnyCase(string name) => Cases.Length == 0 || Cases.Any(@case => HasCase(name, @case));

        /// <summary>Whether a name, its prefix and suffix removed, is in the case. An empty one is in every case.</summary>
        public static bool HasCase(string name, NameCase @case)
        {
            if (name.Length == 0 || @case == NameCase.None)
            {
                return true;
            }

            switch (@case)
            {
                case NameCase.UpperSnake:
                    return IsSnake(name, char.IsUpper);
                case NameCase.LowerSnake:
                    return IsSnake(name, char.IsLower);
                case NameCase.FirstWordUpper:
                    return !char.IsLetter(name[0]) || (char.IsUpper(name[0]) && name.Skip(1).All(c => char.IsDigit(c) || (char.IsLetter(c) && char.IsLower(c))));
                default:
                    if (name.Any(c => !char.IsLetterOrDigit(c)))
                    {
                        return false;
                    }

                    var first = name[0];
                    if (char.IsLetter(first) && (@case == NameCase.Pascal ? !char.IsUpper(first) : !char.IsLower(first)))
                    {
                        return false;
                    }

                    return HasShortAcronyms(name);
            }
        }

        /// <summary>Words of letters in one case and digits, joined by single underscores.</summary>
        private static bool IsSnake(string name, System.Func<char, bool> isInCase) =>
            name.Split('_').All(part => part.Length > 0 && part.All(c => char.IsDigit(c) || (char.IsLetter(c) && isInCase(c))));

        /// <summary>
        /// Two-letter acronyms may be all capitals, longer ones may not: IOStream and OrderID, not
        /// HTTPClient. A run of capitals before a small letter holds the next word's first letter.
        /// </summary>
        private static bool HasShortAcronyms(string name)
        {
            var run = 0;
            for (var i = 0; i <= name.Length; i++)
            {
                if (i < name.Length && char.IsUpper(name[i]))
                {
                    run++;
                    continue;
                }

                var beforeWord = i < name.Length && char.IsLower(name[i]);
                if (run > (beforeWord ? 3 : 2))
                {
                    return false;
                }

                run = 0;
            }

            return true;
        }

        /// <summary>
        /// The name's words in the case; with no `case` test, the name as written. A two-letter
        /// word in capitals stays so in pascal and camel case when <paramref name="keepAcronyms"/>,
        /// which is when the name has small letters: IOStream stays, ORDER_ID gives OrderId.
        /// </summary>
        private static string Recase(string name, NameCase @case, bool keepAcronyms)
        {
            if (@case == NameCase.None)
            {
                return name;
            }

            var words = Split(name).Select(w => w.Text).ToList();
            switch (@case)
            {
                case NameCase.UpperSnake:
                    return string.Join("_", words.Select(w => w.ToUpperInvariant()));
                case NameCase.LowerSnake:
                    return string.Join("_", words.Select(w => w.ToLowerInvariant()));
                case NameCase.FirstWordUpper:
                    var joined = string.Concat(words).ToLowerInvariant();
                    return joined.Length == 0 ? joined : char.ToUpperInvariant(joined[0]) + joined.Substring(1);
            }

            var result = new StringBuilder();
            for (var i = 0; i < words.Count; i++)
            {
                var word = words[i];
                if (i == 0 && @case == NameCase.Camel)
                {
                    result.Append(word.ToLowerInvariant());
                }
                else if (keepAcronyms && word.Length == 2 && word.All(char.IsUpper))
                {
                    result.Append(word);
                }
                else
                {
                    result.Append(char.ToUpperInvariant(word[0])).Append(word.Substring(1).ToLowerInvariant());
                }
            }

            return result.ToString();
        }
    }
}
