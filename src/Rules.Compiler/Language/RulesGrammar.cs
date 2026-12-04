using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Rules.ParserGenerator;

namespace Rules.Compiler.Language
{
    /// <summary>
    /// The parser generated from grammar/rules.ebnf, with the Token, TokenKind, keywords and
    /// punctuation the lexer reads.
    /// </summary>
    [GeneratedParser(
        "rules.ebnf",
        Terminals = ["Identifier", "String", "Integer", "CodeBlock", "NEWLINE", "INDENT", "DEDENT"],
        Lookahead = 2)]
    public static partial class RulesGrammar
    {
        /// <summary>
        /// A span of a .rules file. This part converts it to and from Roslyn's
        /// <see cref="TextSpan"/>, which diagnostics and the syntax records use.
        /// </summary>
        public readonly partial struct Span
        {
            public static implicit operator TextSpan(Span span) => new(span.Start, span.Length);

            public static implicit operator Span(TextSpan span) => new(span.Start, span.Length);
        }

        /// <summary>
        /// A token of a .rules file. The generator writes its kind, text and span. This part adds
        /// the words a syntax error uses for a token.
        /// </summary>
        /// <remarks>
        /// Text is keyword or punctuation text; an identifier's name without '@'; a string's
        /// decoded content; an integer's digits; a code block's content with the fence
        /// indentation removed.
        /// </remarks>
        public readonly partial struct Token
        {
            partial void Describe(ref string description) => description = Kind switch
            {
                TokenKind.EndOfFile => "the end of the file",
                TokenKind.Keyword => $"'{Text}'",
                TokenKind.Punctuation => $"'{Text}'",
                TokenKind.Identifier => $"identifier '{Text}'",
                TokenKind.String => Text.Length <= 30 ? $"string \"{Text}\"" : $"string \"{Text.Substring(0, 27)}...\"",
                TokenKind.Integer => $"number {Text}",
                TokenKind.CodeBlock => "code block",
                TokenKind.Newline => "the end of the line",
                TokenKind.Indent => "an indented line",
                TokenKind.Dedent => "the end of the line",
                TokenKind.Error => $"'{Text}'",
                _ => Kind.ToString(),
            };
        }

        /// <summary>GenericSuffix ::= '&lt;' ','* '&gt;' | '&lt;' TypeRef ( ',' TypeRef )* '&gt;'</summary>
        public sealed partial class GenericSuffixSyntax
        {
            /// <summary>The arity of an open generic suffix: <c>&lt;,&gt;</c> is 2. Zero for a closed one.</summary>
            public int OpenArity => TypeRefs.Count > 0 ? 0 : 1 + Node.FindAll("','").Count();
        }

        /// <summary>A type reference as written, without spaces: <c>System.Collections.Generic.List&lt;int&gt;</c>.</summary>
        public sealed partial class TypeRefSyntax
        {
            public override string ToString() => string.Join(".", NameParts);
        }

        public sealed partial class NamePartSyntax
        {
            public override string ToString()
            {
                var name = Identifier?.Text ?? "";
                return GenericSuffix switch
                {
                    null => name,
                    { OpenArity: > 0 } open => $"{name}<{new string(',', open.OpenArity - 1)}>",
                    { } closed => $"{name}<{string.Join(", ", closed.TypeRefs)}>",
                };
            }
        }

        /// <summary>A pattern as written, wildcards included: <c>Contoso.**.Infrastructure</c>.</summary>
        public sealed partial class PatternSyntax
        {
            /// <summary>Whether a part is <c>*</c> or <c>**</c>.</summary>
            public bool HasWildcards => PatternParts.Any(p => p.Choice is not RulesGrammar.NamePartSyntax);

            public override string ToString() => string.Join(".", PatternParts);
        }

        public sealed partial class PatternPartSyntax
        {
            public override string ToString() => Choice switch
            {
                NamePartSyntax name => name.ToString(),
                OneSegmentPatternPartSyntax => "*",
                AnySegmentsPatternPartSyntax => "**",
                null => "",
            };
        }
    }
}
