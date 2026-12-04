using System;
using Microsoft.CodeAnalysis.Text;

namespace Rules.Compiler.Language
{
    /// <summary>
    /// Maps positions in a code block's content back to the rules file. The lexer removes
    /// the closing fence's indentation from every content line (see CodeBlock in the
    /// grammar), so a content line starts that many columns further right in the file.
    /// </summary>
    public static class CodeBlocks
    {
        /// <param name="file">The rules file.</param>
        /// <param name="block">The code block token's span: from the opening ``` to the closing ```.</param>
        /// <param name="position">A line and character in the block's content.</param>
        /// <returns>The same place as a position in <paramref name="file"/>.</returns>
        public static int ToFile(SourceText file, TextSpan block, LinePosition position)
        {
            var opening = file.Lines.GetLineFromPosition(block.Start).LineNumber;
            var closing = file.Lines.GetLineFromPosition(Math.Max(block.Start, block.End - 1));
            var indent = LeadingWhitespace(file, closing, int.MaxValue);

            // Content lines lie strictly between the fences.
            var lineNumber = Math.Min(opening + 1 + position.Line, Math.Max(opening + 1, closing.LineNumber - 1));
            if (lineNumber >= file.Lines.Count)
            {
                return file.Length;
            }

            var line = file.Lines[lineNumber];
            var start = line.Start + LeadingWhitespace(file, line, indent);
            return Math.Min(start + position.Character, line.End);
        }

        /// <summary>Maps a span within one block's content; see <see cref="ToFile(SourceText, TextSpan, LinePosition)"/>.</summary>
        public static TextSpan ToFile(SourceText file, TextSpan block, LinePositionSpan span)
        {
            var start = ToFile(file, block, span.Start);
            var end = ToFile(file, block, span.End);
            return TextSpan.FromBounds(start, Math.Max(start, end));
        }

        /// <summary>Spaces and tabs at the start of <paramref name="line"/>, at most <paramref name="limit"/>.</summary>
        private static int LeadingWhitespace(SourceText file, TextLine line, int limit)
        {
            var count = 0;
            while (count < limit && line.Start + count < line.End && (file[line.Start + count] == ' ' || file[line.Start + count] == '\t'))
            {
                count++;
            }

            return count;
        }
    }
}
