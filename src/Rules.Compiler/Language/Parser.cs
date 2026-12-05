using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Rules.Compiler.Language
{
    /// <param name="File">Always a tree, with Error and Misplaced nodes where the text is broken.</param>
    public sealed record ParseResult(RulesGrammar.FileSyntax File, ImmutableArray<RulesDiagnostic> Diagnostics)
    {
        public bool HasErrors => Diagnostics.Any(d => d.IsError);

        /// <summary>Where each line the lexer couldn't read starts; such a line gets no other syntax errors.</summary>
        internal ImmutableHashSet<int> LexicalLines { get; init; } = ImmutableHashSet<int>.Empty;
    }

    /// <summary>
    /// Parses a .rules file: <see cref="Lexer"/>, then <see cref="RulesGrammar"/>, the parser
    /// generated from grammar/rules.ebnf, whose <c>Reword</c> puts its errors in the language's
    /// words. It follows the error rules at the end of the grammar: it always returns a tree,
    /// and a line that doesn't parse costs that line only, so one mistake reports one error.
    /// <c>Reword</c> reports a <c>using</c> after an item. The Binder reports the other lines out
    /// of order: a rule's, a case's, a fix's and a selector's.
    /// </summary>
    public static class Parser
    {
        public static ParseResult Parse(string text)
        {
            var diagnostics = new List<RulesDiagnostic>();
            var tokens = Lexer.Lex(text, diagnostics);
            var lexical = diagnostics.Count;
            var result = RulesGrammar.Parse(tokens);
            diagnostics.AddRange(result.Diagnostics.Select(d => new RulesDiagnostic(RulesDiagnostics.SyntaxError, d.Span, d.Message)));

            // One error per mistake: a line the lexer couldn't read gets no parser errors as well.
            var badLines = diagnostics.Take(lexical).Select(d => LineStart(text, d.Span.Start)).ToImmutableHashSet();
            var kept = diagnostics.Where((d, i) => i < lexical || !badLines.Contains(LineStart(text, d.Span.Start)));
            return new ParseResult(new RulesGrammar.FileSyntax(result.Root), kept.OrderBy(d => d.Span.Start).ToImmutableArray())
            {
                LexicalLines = badLines,
            };
        }

        /// <summary>Where the line holding <paramref name="offset"/> starts.</summary>
        internal static int LineStart(string text, int offset) =>
            offset == 0 ? 0 : text.LastIndexOf('\n', Math.Min(offset, text.Length) - 1) + 1;
    }
}
