using System.Collections.Generic;
using Microsoft.CodeAnalysis.Text;
using MiniDsl;

namespace Nosfy.Compiler.Language
{
    /// <summary>
    /// Nosfy's tokens: the Token and TokenKind types MiniDsl generates from nosfy.ebnf, with the
    /// keywords and punctuation the grammar quotes. <see cref="Lex"/> runs the hand-written
    /// <see cref="Lexer"/>: MiniDsl's generated Lex can't read Nosfy's comments, strings, code
    /// blocks or parentheses yet. <see cref="NosfyGrammar"/> parses its tokens.
    /// </summary>
    [GeneratedLexer("nosfy.ebnf", Terminals = new[] { "Identifier", "String", "Integer", "InlineCode", "AttributeCode", "CodeBlock", "NEWLINE", "INDENT", "DEDENT" })]
    public static partial class NosfyLexer
    {
        /// <summary>Nosfy's <see cref="Lexer"/>; what it can't read is a lexical problem.</summary>
        public static partial IReadOnlyList<Token> Lex(string text, Problems problems)
        {
            var errors = new List<NosfyDiagnostic>();
            var tokens = Lexer.Lex(text, errors);
            foreach (var error in errors)
            {
                problems.Error(error.Span, error.Message, error.Descriptor.Id);
            }

            return tokens;
        }

        /// <summary>
        /// A span of a .nosfy file. This part converts it to and from Roslyn's
        /// <see cref="TextSpan"/>, which diagnostics use.
        /// </summary>
        public readonly partial struct Span
        {
            public static implicit operator TextSpan(Span span) => new(span.Start, span.Length);

            public static implicit operator Span(TextSpan span) => new(span.Start, span.Length);
        }
    }
}
