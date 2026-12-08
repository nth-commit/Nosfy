using System.Collections.Immutable;
using System.Linq;

namespace Nosfy.Compiler.Language
{
    /// <param name="File">Always a tree, with Error and Misplaced nodes where the text is broken.</param>
    public sealed record ParseResult(NosfyGrammar.FileSyntax File, ImmutableArray<NosfyDiagnostic> Diagnostics)
    {
        public bool HasErrors => Diagnostics.Any(d => d.IsError);
    }

    /// <summary>
    /// Parses a .nosfy file: <see cref="Lexer"/>, then <see cref="NosfyGrammar"/>, the parser
    /// generated from nosfy.ebnf, whose <c>Reword</c> puts its errors in the language's
    /// words. It follows the error rules at the end of the grammar: it always returns a tree,
    /// and a line that doesn't parse costs that line only, so one mistake reports one error.
    /// <c>Reword</c> reports a <c>using</c> after an item. The Binder reports the other lines out
    /// of order: a rule's, a case's, a fix's and a selector's.
    /// </summary>
    public static class Parser
    {
        public static ParseResult Parse(string text)
        {
            var compilation = NosfyCompiler.Compile(text);
            return new ParseResult(compilation.Syntax, compilation.Problems.Select(NosfyDiagnostics.From).ToImmutableArray());
        }
    }
}
