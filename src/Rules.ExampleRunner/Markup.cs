using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace Rules.ExampleRunner
{
    /// <summary>Example code with its [| |] markers removed.</summary>
    /// <param name="Code">The code the example compiles.</param>
    /// <param name="Spans">The marked spans, as positions in <paramref name="Code"/>.</param>
    /// <param name="Markers">Each position in <paramref name="Code"/> where a two-character marker was removed.</param>
    public sealed record MarkedCode(string Code, ImmutableArray<TextSpan> Spans, ImmutableArray<int> Markers)
    {
        /// <summary>Maps a span of <see cref="Code"/> to the same text in the marked original.</summary>
        public TextSpan ToMarked(TextSpan span)
        {
            // A span starting at a marker starts after it; a span ending at a marker ends before it.
            var start = span.Start + 2 * Markers.Count(m => m <= span.Start);
            var end = span.End + 2 * Markers.Count(m => m < span.End);
            return TextSpan.FromBounds(start, System.Math.Max(start, end));
        }
    }

    /// <summary>Strips [| |] span markers from example code and records where they were.</summary>
    public static class Markup
    {
        public static MarkedCode Parse(string marked)
        {
            var code = new StringBuilder(marked.Length);
            var spans = ImmutableArray.CreateBuilder<TextSpan>();
            var markers = ImmutableArray.CreateBuilder<int>();
            var start = -1;
            for (var i = 0; i < marked.Length; i++)
            {
                if (start < 0 && string.CompareOrdinal(marked, i, "[|", 0, 2) == 0)
                {
                    start = code.Length;
                    markers.Add(code.Length);
                    i++;
                }
                else if (start >= 0 && string.CompareOrdinal(marked, i, "|]", 0, 2) == 0)
                {
                    spans.Add(TextSpan.FromBounds(start, code.Length));
                    markers.Add(code.Length);
                    start = -1;
                    i++;
                }
                else
                {
                    code.Append(marked[i]);
                }
            }

            return new MarkedCode(code.ToString(), spans.ToImmutable(), markers.ToImmutable());
        }
    }
}
