using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Rules.Compiler.Language
{
    /// <param name="RuleSet">Always a tree, with missing tokens and error nodes where the text is broken.</param>
    public sealed record ParseResult(RuleSetSyntax RuleSet, ImmutableArray<RulesDiagnostic> Diagnostics)
    {
        public bool HasErrors => Diagnostics.Any(d => d.IsError);
    }

    /// <summary>
    /// Parses a .rules file: <see cref="Lexer"/>, then <see cref="RulesGrammar"/>, the parser
    /// generated from grammar/rules.ebnf, then <see cref="SyntaxBuilder"/>, which turns its
    /// tree into the syntax records. It follows the error rules at the end of the grammar: it
    /// always returns a tree, and a line that doesn't parse costs that line only, so one
    /// mistake reports one error. The Binder reports a rule's lines out of order.
    /// </summary>
    public static class Parser
    {
        public static ParseResult Parse(string text)
        {
            var diagnostics = new List<RulesDiagnostic>();
            var tokens = Lexer.Lex(text, diagnostics);
            var lexical = diagnostics.Count;
            var ruleSet = new SyntaxBuilder(tokens, RulesGrammar.Parse(tokens), diagnostics).Build();

            // One error per mistake: a line the lexer couldn't read gets no parser errors as well.
            var badLines = new HashSet<int>(diagnostics.Take(lexical).Select(d => LineStart(text, d.Span.Start)));
            var kept = diagnostics.Where((d, i) => i < lexical || !badLines.Contains(LineStart(text, d.Span.Start)));
            return new ParseResult(ruleSet, kept.OrderBy(d => d.Span.Start).ToImmutableArray());
        }

        /// <summary>Where the line holding <paramref name="offset"/> starts.</summary>
        internal static int LineStart(string text, int offset) =>
            offset == 0 ? 0 : text.LastIndexOf('\n', Math.Min(offset, text.Length) - 1) + 1;
    }
}
