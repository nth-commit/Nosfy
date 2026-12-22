using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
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
        private static readonly string[] PlaceholderKeys = { "Rules.Symbol", "Rules.Target", "Rules.Site", "Rules.Rule", "Rules.Expected", "Rules.Name" };

        /// <summary>The slot of an effect's first type variable, after {symbol} to {name}; the rest follow in order.</summary>
        public const int FirstVariableSlot = 6;

        /// <summary>The property holding a type variable's value, by its place among the effect's variables.</summary>
        private static string VariableKey(int index) => "Rules.Variable." + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <param name="caseNumber">The case's number in its rule, from 1; a rule without cases has one.</param>
        /// <param name="expected">The name or file that would satisfy a `require`; empty for other effects.</param>
        /// <param name="name">The simple name of the declaration or symbol the diagnostic is about; empty for none.</param>
        /// <param name="variables">The types the effect's type variables are bound to, in C# form and in order; null for none.</param>
        public static ImmutableDictionary<string, string?> Properties(int caseNumber, string symbol, string target, string site, string rule, string expected = "", string name = "", string[]? variables = null)
        {
            var properties = ImmutableDictionary<string, string?>.Empty
                .Add(CaseKey, caseNumber.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Add(PlaceholderKeys[0], symbol)
                .Add(PlaceholderKeys[1], target)
                .Add(PlaceholderKeys[2], site)
                .Add(PlaceholderKeys[3], rule)
                .Add(PlaceholderKeys[4], expected)
                .Add(PlaceholderKeys[5], name);
            for (var i = 0; variables != null && i < variables.Length; i++)
            {
                properties = properties.Add(VariableKey(i), variables[i]);
            }

            return properties;
        }

        /// <summary>
        /// A rule's diagnostic, with the message's arguments in the slots the rules compiler numbers
        /// them by, and the same values in its properties. {rule} is the descriptor's ID.
        /// </summary>
        /// <param name="additionalLocations">Other places the diagnostic is about, such as the counterparts a `require counterpart` found; null for none.</param>
        public static Diagnostic Create(DiagnosticDescriptor descriptor, Location location, int caseNumber, string symbol, string target, string site, string expected = "", string name = "", string[]? variables = null, System.Collections.Generic.IEnumerable<Location>? additionalLocations = null)
        {
            var arguments = new object[FirstVariableSlot + (variables?.Length ?? 0)];
            arguments[0] = symbol;
            arguments[1] = target;
            arguments[2] = site;
            arguments[3] = descriptor.Id;
            arguments[4] = expected;
            arguments[5] = name;
            if (variables != null)
            {
                System.Array.Copy(variables, 0, arguments, FirstVariableSlot, variables.Length);
            }

            return Diagnostic.Create(descriptor, location, additionalLocations, Properties(caseNumber, symbol, target, site, descriptor.Id, expected, name, variables), arguments);
        }

        /// <summary>A symbol's simple name, as {name} prints it: a constructor's is its type's, and a name has no arity.</summary>
        public static string NameOf(ISymbol? symbol) => symbol switch
        {
            null => "",
            IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor } method => method.ContainingType.Name,
            _ => symbol.Name,
        };

        /// <summary>A placeholder's value: "symbol", "target", "site", "rule", "expected" or "name"; null when the diagnostic has none.</summary>
        public static string? Value(Diagnostic diagnostic, string placeholder) =>
            diagnostic.Properties.TryGetValue("Rules." + char.ToUpperInvariant(placeholder[0]) + placeholder.Substring(1), out var value) ? value : null;

        /// <summary>The case that reported <paramref name="diagnostic"/>, from 1.</summary>
        public static int Case(Diagnostic diagnostic) =>
            diagnostic.Properties.TryGetValue(CaseKey, out var value) && int.TryParse(value, out var number) ? number : 1;

        /// <summary>
        /// Fills a format whose {0} to {5} stand for the diagnostic's symbol, target, site, rule,
        /// expected and name, and {6} on for the effect's type variables, as the rules compiler
        /// numbers message placeholders.
        /// </summary>
        /// <param name="expected">Replaces the diagnostic's {expected}, as a code action's own alternative does; null keeps it.</param>
        public static string Format(string format, Diagnostic diagnostic, string? expected = null)
        {
            var count = 0;
            while (diagnostic.Properties.ContainsKey(VariableKey(count)))
            {
                count++;
            }

            var values = new object[FirstVariableSlot + count];
            for (var i = 0; i < PlaceholderKeys.Length; i++)
            {
                values[i] = diagnostic.Properties.TryGetValue(PlaceholderKeys[i], out var value) ? value ?? "" : "";
            }

            for (var i = 0; i < count; i++)
            {
                values[FirstVariableSlot + i] = diagnostic.Properties[VariableKey(i)] ?? "";
            }

            if (expected != null)
            {
                values[4] = expected;
            }

            return string.Format(System.Globalization.CultureInfo.InvariantCulture, format, values);
        }
    }
}
