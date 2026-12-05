using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Rules.Engine
{
    /// <summary>
    /// What a rule's diagnostic carries in its properties for the rule set's code fixes: the case
    /// that reported it, and the values of the message placeholders, for fix titles. Properties
    /// survive where the descriptor's message arguments don't, such as in the IDE.
    /// </summary>
    public static class DiagnosticArguments
    {
        private const string CaseKey = "Rules.Case";
        private const string MarkerKey = "Rules.Marker";

        /// <summary>The properties of a diagnostic on a TODO marker: it has no case, and no fix applies to it.</summary>
        public static readonly ImmutableDictionary<string, string?> MarkerProperties =
            ImmutableDictionary<string, string?>.Empty.Add(MarkerKey, "true");

        /// <summary>Whether <paramref name="diagnostic"/> is on a TODO marker a fix left, not on a violation.</summary>
        public static bool IsMarker(Diagnostic diagnostic) => diagnostic.Properties.ContainsKey(MarkerKey);
        private static readonly string[] PlaceholderKeys = { "Rules.Symbol", "Rules.Target", "Rules.Site", "Rules.Rule", "Rules.Expected" };

        /// <param name="caseNumber">The case's number in its rule, from 1; a rule without cases has one.</param>
        /// <param name="expected">The name that would satisfy a `require` with name tests; empty for other effects.</param>
        public static ImmutableDictionary<string, string?> Properties(int caseNumber, string symbol, string target, string site, string rule, string expected = "") =>
            ImmutableDictionary<string, string?>.Empty
                .Add(CaseKey, caseNumber.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Add(PlaceholderKeys[0], symbol)
                .Add(PlaceholderKeys[1], target)
                .Add(PlaceholderKeys[2], site)
                .Add(PlaceholderKeys[3], rule)
                .Add(PlaceholderKeys[4], expected);

        /// <summary>A placeholder's value: "symbol", "target", "site", "rule" or "expected"; null when the diagnostic has none.</summary>
        public static string? Value(Diagnostic diagnostic, string placeholder) =>
            diagnostic.Properties.TryGetValue("Rules." + char.ToUpperInvariant(placeholder[0]) + placeholder.Substring(1), out var value) ? value : null;

        /// <summary>The case that reported <paramref name="diagnostic"/>, from 1.</summary>
        public static int Case(Diagnostic diagnostic) =>
            diagnostic.Properties.TryGetValue(CaseKey, out var value) && int.TryParse(value, out var number) ? number : 1;

        /// <summary>
        /// Fills a format whose {0} to {4} stand for {symbol}, {target}, {site}, {rule} and
        /// {expected}, as the rules compiler numbers message placeholders.
        /// </summary>
        /// <param name="expected">Replaces the diagnostic's {expected}, as a code action's own alternative does; null keeps it.</param>
        public static string Format(string format, Diagnostic diagnostic, string? expected = null)
        {
            var values = new object[PlaceholderKeys.Length];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = diagnostic.Properties.TryGetValue(PlaceholderKeys[i], out var value) ? value ?? "" : "";
            }

            if (expected != null)
            {
                values[4] = expected;
            }

            return string.Format(System.Globalization.CultureInfo.InvariantCulture, format, values);
        }
    }
}
