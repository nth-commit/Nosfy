namespace Nosfy.Compiler.Generation
{
    /// <summary>
    /// The custom tag on each descriptor of a rule with cases, so the example runner can tell
    /// which case reported a diagnostic. Cases are numbered from 1, in file order.
    /// </summary>
    public static class CaseTags
    {
        private const string Prefix = "RulesCase:";

        public static string For(int number) => Prefix + number;

        /// <summary>The case number a descriptor's tags name, or null for a rule without cases.</summary>
        public static int? Of(System.Collections.Generic.IEnumerable<string> tags)
        {
            foreach (var tag in tags)
            {
                if (tag.StartsWith(Prefix, System.StringComparison.Ordinal) && int.TryParse(tag.Substring(Prefix.Length), out var number))
                {
                    return number;
                }
            }

            return null;
        }
    }
}
