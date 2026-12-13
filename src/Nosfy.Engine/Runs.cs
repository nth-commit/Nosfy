namespace Nosfy.Engine
{
    /// <summary>
    /// The entries of a pattern that matches a sequence in order, as a type argument list or a
    /// parameter list: what each entry that isn't <c>..</c> holds for.
    /// </summary>
    internal interface IRunEntries
    {
        /// <summary>
        /// Whether entry <paramref name="part"/> holds for item <paramref name="at"/> of the
        /// sequence. An entry may bind something when it holds, as a type variable does.
        /// </summary>
        bool Matches(int part, int at);

        /// <summary>Undoes what <see cref="Matches"/> bound when it held, before the search tries another split.</summary>
        void Undo(int part, int at);

        /// <summary>Called at each whole match, with its bindings in place; true ends the search.</summary>
        bool Found();
    }

    /// <summary>
    /// Matches a sequence against a pattern in which an entry may be <c>..</c>, any run of items,
    /// none included: <c>Func&lt;.., bool&gt;</c> for type arguments and
    /// <c>Join(.., char, ..)</c> for parameters. The other entries match one item each, in order.
    /// A pattern can match one sequence in several ways, as <c>&lt;.., $T, ..&gt;</c> does
    /// <c>&lt;A, B&gt;</c>: the search tries each, undoing an entry's bindings before the next.
    /// </summary>
    internal static class Runs
    {
        /// <summary>Whether the sequence matches; with entries that bind, each whole match is passed to <see cref="IRunEntries.Found"/> until it says to stop.</summary>
        /// <param name="runs">For each entry, whether it is <c>..</c>.</param>
        /// <param name="count">The number of items in the sequence.</param>
        /// <param name="entries">What each other entry holds for. A struct, so a match allocates nothing.</param>
        /// <returns>Whether <see cref="IRunEntries.Found"/> ended the search.</returns>
        public static bool Match<TEntries>(bool[] runs, int count, TEntries entries)
            where TEntries : struct, IRunEntries =>
            Match(runs, count, ref entries, 0, 0);

        /// <summary>Searches the items from <paramref name="at"/> on against the entries from <paramref name="part"/> on.</summary>
        private static bool Match<TEntries>(bool[] runs, int count, ref TEntries entries, int at, int part)
            where TEntries : struct, IRunEntries
        {
            if (part == runs.Length)
            {
                return at == count && entries.Found();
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

            if (at >= count || !entries.Matches(part, at))
            {
                return false;
            }

            if (Match(runs, count, ref entries, at + 1, part + 1))
            {
                return true;
            }

            entries.Undo(part, at);
            return false;
        }
    }
}
