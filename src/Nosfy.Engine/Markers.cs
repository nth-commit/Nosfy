using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Nosfy.Engine
{
    /// <summary>
    /// TODO markers: comments of the form `TODO(RuleId): note`, as a fix writes them for each
    /// $todo, or a person copies them.
    /// </summary>
    internal static class Markers
    {
        private static readonly Regex Pattern = new Regex(
            @"^(?://|/\*)\s*TODO\((?<id>[A-Z][A-Z0-9]*[0-9])\):\s*(?<note>.*?)\s*(?:\*/)?$",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);

        private const string Opening = "TODO(";

        /// <summary>Whether <paramref name="text"/> spells a marker's opening anywhere; without one, it holds no marker.</summary>
        public static bool MayBeIn(SourceText text)
        {
            // In chunks that overlap by the opening's length less one, so none is split unseen.
            const int size = 4096;
            var buffer = new char[size];
            for (var start = 0; start < text.Length; start += size - (Opening.Length - 1))
            {
                var count = System.Math.Min(size, text.Length - start);
                text.CopyTo(start, buffer, 0, count);
                if (new string(buffer, 0, count).IndexOf(Opening, System.StringComparison.Ordinal) >= 0)
                {
                    return true;
                }

                if (start + count == text.Length)
                {
                    break;
                }
            }

            return false;
        }

        /// <summary>Each marker in <paramref name="root"/>, in order: its comment, the rule it names, and its note.</summary>
        public static IEnumerable<(SyntaxTrivia Comment, string RuleId, string Note)> In(SyntaxNode root)
        {
            foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
            {
                if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
                {
                    continue;
                }

                var match = Pattern.Match(trivia.ToString());
                if (match.Success)
                {
                    yield return (trivia, match.Groups["id"].Value, match.Groups["note"].Value);
                }
            }
        }
    }
}
