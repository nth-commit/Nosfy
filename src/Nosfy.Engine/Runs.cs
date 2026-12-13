namespace Nosfy.Engine
{
    /// <summary>
    /// The entries of a pattern that matches a sequence in order, as a type argument list or a
    /// parameter list: what each entry that isn't <c>..</c> holds for.
    /// </summary>
    internal interface IRunEntries
    {
        /// <summary>Whether entry <paramref name="part"/> holds for item <paramref name="at"/> of the sequence.</summary>
        bool Matches(int part, int at);
    }

    /// <summary>
    /// Matches a sequence against a pattern in which an entry may be <c>..</c>, any run of items,
    /// none included: <c>Func&lt;.., bool&gt;</c> for type arguments and
    /// <c>Join(.., char, ..)</c> for parameters. The other entries match one item each, in order.
    /// </summary>
    internal static class Runs
    {
        /// <param name="runs">For each entry, whether it is <c>..</c>.</param>
        /// <param name="count">The number of items in the sequence.</param>
        /// <param name="entries">What each other entry holds for. A struct, so a match allocates nothing.</param>
        public static bool Match<TEntries>(bool[] runs, int count, TEntries entries)
            where TEntries : struct, IRunEntries =>
            Match(runs, count, ref entries, 0, 0);

        /// <summary>Whether the items from <paramref name="at"/> on match the entries from <paramref name="part"/> on.</summary>
        private static bool Match<TEntries>(bool[] runs, int count, ref TEntries entries, int at, int part)
            where TEntries : struct, IRunEntries
        {
            if (part == runs.Length)
            {
                return at == count;
            }

            if (runs[part])
            {
                for (var next = at; next <= count; next++)
                {
                    if (Match(runs, count, ref entries, next, part + 1))
                    {
                        return true;
                    }
                }

                return false;
            }

            return at < count && entries.Matches(part, at) && Match(runs, count, ref entries, at + 1, part + 1);
        }
    }
}
