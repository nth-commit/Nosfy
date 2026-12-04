using System.Text.RegularExpressions;
using Rules.Compiler.Language;
using Rules.ParserGenerator;

namespace Rules.Compiler.Tests.Grammar
{
    /// <summary>
    /// A parser generated from grammar/rules.ebnf over the compiler's tokens. It runs beside
    /// the hand-written <see cref="Parser"/>, which it is meant to replace: see GeneratedParserTests.
    /// </summary>
    [GeneratedParser("rules.ebnf", typeof(Token), Terminals = new[] { "Identifier", "RuleId", "String", "Integer", "CodeBlock", "NEWLINE", "INDENT", "DEDENT" }, Lookahead = 2)]
    internal static partial class RulesGrammar
    {
        private static readonly Regex RuleIdPattern = new Regex("^[A-Z][A-Z0-9]*[0-9]$");

        private static partial bool Matches(Token token, string terminal) => terminal switch
        {
            "Identifier" => token.Kind == TokenKind.Identifier,
            "RuleId" => token.Kind == TokenKind.Identifier && RuleIdPattern.IsMatch(token.Value),
            "String" => token.Kind == TokenKind.String,
            "Integer" => token.Kind == TokenKind.Integer,
            "CodeBlock" => token.Kind == TokenKind.CodeBlock,
            "NEWLINE" => token.Kind == TokenKind.Newline,
            "INDENT" => token.Kind == TokenKind.Indent,
            "DEDENT" => token.Kind == TokenKind.Dedent,
            _ => token.Kind is TokenKind.Keyword or TokenKind.Punctuation
                && terminal.Length == token.Value.Length + 2
                && string.CompareOrdinal(terminal, 1, token.Value, 0, token.Value.Length) == 0,
        };

        private static partial bool IsEnd(Token token) => token.Kind == TokenKind.EndOfFile;

        private static partial bool IsError(Token token) => token.Kind == TokenKind.Bad;

        private static partial int StartOf(Token token) => token.Span.Start;

        private static partial int EndOf(Token token) => token.Span.End;

        private static partial string Describe(Token token) => token.Describe();
    }
}
