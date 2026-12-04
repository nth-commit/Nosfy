using System.Collections.Generic;
using Microsoft.CodeAnalysis.Text;

namespace Rules.Compiler.Language
{
    public enum TokenKind
    {
        EndOfFile,
        Keyword,
        Punctuation,
        Identifier,
        String,
        Integer,
        CodeBlock,

        /// <summary>Layout: the next line starts at the same indentation.</summary>
        Newline,

        /// <summary>Layout: the next line is indented deeper.</summary>
        Indent,

        /// <summary>Layout: an indented block ends.</summary>
        Dedent,

        /// <summary>
        /// Text the lexer couldn't read, such as a stray character. The lexer has
        /// reported it; the parser fails the line without reporting it again.
        /// </summary>
        Bad,
    }

    /// <summary>
    /// A token of a .rules file.
    /// </summary>
    /// <param name="Value">
    /// Keyword or punctuation text; identifier name without '@'; decoded string
    /// content; integer digits; code block content with the fence indentation removed.
    /// </param>
    public sealed record Token(TokenKind Kind, string Value, TextSpan Span)
    {
        public bool Is(TokenKind kind, string value) => Kind == kind && Value == value;

        public bool IsKeyword(string value) => Is(TokenKind.Keyword, value);

        public bool IsPunctuation(string value) => Is(TokenKind.Punctuation, value);

        public string Describe() => Kind switch
        {
            TokenKind.EndOfFile => "the end of the file",
            TokenKind.Keyword => $"'{Value}'",
            TokenKind.Punctuation => $"'{Value}'",
            TokenKind.Identifier => $"identifier '{Value}'",
            TokenKind.String => Value.Length <= 30 ? $"string \"{Value}\"" : $"string \"{Value.Substring(0, 27)}...\"",
            TokenKind.Integer => $"number {Value}",
            TokenKind.CodeBlock => "code block",
            TokenKind.Newline => "the end of the line",
            TokenKind.Indent => "an indented line",
            TokenKind.Dedent => "the end of the line",
            TokenKind.Bad => $"'{Value}'",
            _ => Kind.ToString(),
        };
    }

    public static class Keywords
    {
        /// <summary>
        /// Every keyword in grammar/rules.ebnf. Keywords are reserved; a C# name that
        /// collides with one is written with a leading '@'.
        /// </summary>
        public static readonly HashSet<string> All = new HashSet<string>
        {
            "abstract", "add", "any", "assembly", "async", "at", "attribute", "because", "becomes",
            "camel", "case", "category", "class", "const", "constructor", "contains",
            "counterexample", "custom", "delegate", "derives", "either", "enum", "error", "event",
            "example", "examples", "field", "file", "selector", "fix", "forbid", "function", "help",
            "hidden", "implements", "in", "info", "interface", "internal", "is", "local",
            "lower_snake", "member", "message", "method", "modifier", "namespace", "neither",
            "nested", "not", "on", "or", "override", "parameter", "parameters", "partial", "pascal",
            "prefix", "prelude", "private", "property", "protected", "public", "readonly", "record",
            "remove", "rename", "replace", "require", "restrict", "returns", "rule", "ruleset",
            "sealed", "selector", "severity", "site", "statement", "static", "struct", "suffix", "symbol",
            "target", "to", "todo", "type", "typeparam", "upper_snake", "using", "version",
            "virtual", "warning", "with", "word",
        };

        /// <summary>Punctuation, longest first so `**` lexes as one token.</summary>
        public static readonly string[] Punctuation = { "**", "(", ")", "*", ",", ".", "<", "=", ">" };

        /// <summary>
        /// C# type keywords. As a condition, one of these names a type, never a selector.
        /// </summary>
        public static readonly HashSet<string> CSharpTypes = new HashSet<string>
        {
            "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "nint",
            "nuint", "long", "ulong", "short", "ushort", "object", "string", "void",
        };
    }
}
