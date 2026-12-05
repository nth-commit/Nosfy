using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Rules.Engine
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
