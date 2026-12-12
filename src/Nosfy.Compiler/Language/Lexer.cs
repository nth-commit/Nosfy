using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;

namespace Nosfy.Compiler.Language
{
    /// <summary>
    /// Splits a .nosfy file into tokens, following the Lexical grammar section of
    /// nosfy.ebnf. Whitespace and comments are dropped; line structure
    /// becomes Newline, Indent and Dedent tokens (see Layout in docs/files.md).
    /// </summary>
    public sealed class Lexer
    {
        private readonly string _text;
        private readonly List<Token> _tokens = new List<Token>();
        private readonly List<NosfyDiagnostic> _diagnostics;
        private int _pos;

        private Lexer(string text, List<NosfyDiagnostic> diagnostics)
        {
            _text = text;
            _diagnostics = diagnostics;
        }

        public static ImmutableArray<Token> Lex(string text, List<NosfyDiagnostic> diagnostics)
        {
            var lexer = new Lexer(text, diagnostics);
            lexer.Run();
            return lexer.Layout();
        }

        private char Current => _pos < _text.Length ? _text[_pos] : '\0';

        private char Peek(int offset) => _pos + offset < _text.Length ? _text[_pos + offset] : '\0';

        private bool StartsWith(string s) => string.CompareOrdinal(_text, _pos, s, 0, s.Length) == 0;

        /// <summary>Lines that already have a lexical error, by the offset where they start.</summary>
        private readonly HashSet<int> _linesWithErrors = new HashSet<int>();

        /// <summary>The start of the last line holding a stray ```, or -1.</summary>
        private int _strayFenceLine = -1;

        /// <summary>Reports a lexical error, at most one per line: one mistake often breaks a line in several places.</summary>
        private void Error(int start, int length, string message)
        {
            var lineStart = start == 0 ? 0 : _text.LastIndexOf('\n', start - 1) + 1;
            if (_linesWithErrors.Add(lineStart))
            {
                _diagnostics.Add(new NosfyDiagnostic(NosfyDiagnostics.SyntaxError, new TextSpan(start, Math.Min(length, _text.Length - start)), message));
            }
        }

        private void Add(TokenKind kind, string value, int start) =>
            _tokens.Add(new Token(kind, value, TextSpan.FromBounds(start, _pos)));

        private void Run()
        {
            while (_pos < _text.Length)
            {
                var c = Current;
                var start = _pos;

                if (char.IsWhiteSpace(c))
                {
                    _pos++;
                }
                else if (StartsWith("//"))
                {
                    while (_pos < _text.Length && Current != '\n')
                    {
                        _pos++;
                    }
                }
                else if (StartsWith("/*"))
                {
                    var end = _text.IndexOf("*/", _pos + 2, System.StringComparison.Ordinal);
                    if (end < 0)
                    {
                        Error(start, 2, "Unterminated comment");
                        _pos = _text.Length;
                    }
                    else
                    {
                        _pos = end + 2;
                    }
                }
                else if (StartsWith("```"))
                {
                    LexCodeBlock();
                }
                else if (c == '"')
                {
                    LexString();
                }
                else if (c == '`')
                {
                    LexInlineCode();
                }
                else if (c == '[')
                {
                    // The language's earlier attribute syntax, '[A]', and 'add [C#]' in a fix.
                    // The Error token keeps the parser from reporting the line again.
                    LexBrackets();
                }
                else if (char.IsDigit(c))
                {
                    while (char.IsDigit(Current))
                    {
                        _pos++;
                    }

                    Add(TokenKind.Integer, _text.Substring(start, _pos - start), start);
                }
                else if (c == '@' || c == '_' || char.IsLetter(c))
                {
                    LexWord();
                }
                else if (c == '$' && !(Peek(1) == '_' || char.IsLetter(Peek(1))))
                {
                    // A type variable's name follows its '$' with nothing between, as in '$T'.
                    // The Bad token keeps the parser from reporting the line again.
                    _pos++;
                    Error(start, 1, "'$' starts a type variable, and its name follows with nothing between, as in 'IHandler<$T>'");
                    Add(TokenKind.Error, "$", start);
                }
                else if (MatchPunctuation() is { } punctuation)
                {
                    _pos += punctuation.Length;
                    Add(TokenKind.Punctuation, punctuation, start);
                }
                else
                {
                    // A run of unreadable characters is one mistake. It's reported here; the
                    // parser treats the Bad token's line as already reported.
                    _pos++;
                    while (_pos < _text.Length && !StartsToken())
                    {
                        _pos++;
                    }

                    var bad = _text.Substring(start, _pos - start);
                    var lineStart = _text.LastIndexOf('\n', start) + 1;
                    if (AliasLine.Match(_text, lineStart, _text.Length - lineStart) is { Success: true } line)
                    {
                        // The '=' or ';' of a C# using directive, or an '=' in an alias.
                        Error(line.Index, line.Groups["keyword"].Length, AliasLineError(line));
                    }

                    Error(start, bad.Length, bad.Length == 1 ? $"Unexpected character '{bad}'" : $"Unexpected characters '{bad}'");
                    Add(TokenKind.Error, bad, start);
                }
            }
        }

        private static readonly Regex AliasLine = new Regex(
            @"\G(?<keyword>using)[ ]+(?:static[ ]+)?(?:(?<name>\w+)[ ]*=[ ]*)?(?<target>\w+(?:\.\w+)*)",
            RegexOptions.CultureInvariant);

        private static string AliasLineError(Match line)
        {
            var name = line.Groups["name"].Success ? line.Groups["name"].Value : null;
            return NosfyGrammar.UsingError(name, line.Groups["target"].Value);
        }

        private bool LineBreakBetween(int start, int end) => _text.IndexOf('\n', start, end - start) >= 0;

        /// <summary>An inline template, `…`: C# up to the next backtick on the line, with no escapes.</summary>
        private void LexInlineCode()
        {
            var start = _pos;
            var close = _text.IndexOf('`', _pos + 1);
            var lineEnd = _text.IndexOf('\n', _pos + 1);
            if (close < 0 || (lineEnd >= 0 && close > lineEnd))
            {
                var end = lineEnd < 0 ? _text.Length : lineEnd;
                Error(start, end - start, "Unterminated template; close it with ` on the same line, or use a ``` block for C# on several lines");
                _pos = end;
                Add(TokenKind.InlineCode, _text.Substring(start + 1, end - start - 1).TrimEnd('\r'), start);
                Add(TokenKind.Error, "", _pos);
                return;
            }

            _pos = close + 1;
            Add(TokenKind.InlineCode, _text.Substring(start + 1, close - start - 1), start);
        }

        /// <summary>
        /// Text in brackets, which the language doesn't read: an attribute is 'attribute=A', and
        /// the C# that 'add' inserts goes between backticks. The brackets run to the ']' that
        /// matches the '[' on its line, past the brackets and strings inside.
        /// </summary>
        private void LexBrackets()
        {
            var start = _pos;
            var depth = 0;
            var i = _pos;
            var end = -1;
            while (i < _text.Length && _text[i] != '\n')
            {
                var c = _text[i];
                if (c == '"' || c == '\'')
                {
                    // A C# string or character literal, with its escapes.
                    var quote = c;
                    i++;
                    while (i < _text.Length && _text[i] != quote && _text[i] != '\n')
                    {
                        i += _text[i] == '\\' && i + 1 < _text.Length && _text[i + 1] != '\n' ? 2 : 1;
                    }

                    if (i == _text.Length || _text[i] == '\n')
                    {
                        break;
                    }
                }
                else if (c == '[')
                {
                    depth++;
                }
                else if (c == ']' && --depth == 0)
                {
                    end = i + 1;
                    break;
                }

                i++;
            }

            _pos = end < 0 ? i : end;
            var inner = _text.Substring(start + 1, Math.Max(0, (end < 0 ? i : end - 1) - start - 1)).Trim();
            var afterAdd = _tokens.Count > 0 && _tokens[_tokens.Count - 1] is { Kind: TokenKind.Keyword, Text: "add" } add && !LineBreakBetween(add.Span.End, start);
            var name = System.Text.RegularExpressions.Regex.IsMatch(inner, @"^[A-Za-z_@][A-Za-z0-9_.]*$") ? inner : "Xunit.Fact";
            Error(start, _pos - start, afterAdd
                ? $"'add' takes the C# it inserts between backticks, as in 'add `[{(inner.Length > 0 ? inner : "System.Serializable")}]`'"
                : $"For an attribute, write 'attribute={name}'");
            Add(TokenKind.Error, _text.Substring(start, _pos - start), start);
        }

        private string? MatchPunctuation()
        {
            foreach (var punctuation in NosfyLexer.Punctuation)
            {
                if (StartsWith(punctuation))
                {
                    return punctuation;
                }
            }

            return null;
        }

        /// <summary>
        /// Inserts layout tokens. A token starts a line when the token before it ends
        /// on an earlier line; its column is the line's indentation. Parentheses
        /// suspend layout, so a parameter list may span lines, and so does a value that ends a
        /// line with '|', on lines indented deeper than the one it starts on.
        /// </summary>
        private ImmutableArray<Token> Layout()
        {
            var lineStarts = new List<int> { 0 };
            for (var i = 0; i < _text.Length; i++)
            {
                if (_text[i] == '\n')
                {
                    lineStarts.Add(i + 1);
                }
            }

            int LineOf(int offset)
            {
                var index = lineStarts.BinarySearch(offset);
                return index >= 0 ? index : ~index - 1;
            }

            var result = ImmutableArray.CreateBuilder<Token>(_tokens.Count * 2);
            var indents = new Stack<int>();
            indents.Push(0);
            var depth = 0;
            var angles = 0;
            var continuationColumn = -1;
            Token? previous = null;
            Token? beforeLast = null;
            foreach (var token in _tokens)
            {
                var line = LineOf(token.Span.Start);
                var column = token.Span.Start - lineStarts[line];
                var at = new TextSpan(token.Span.Start, 0);
                if (token.Kind == TokenKind.Error && token.Span.Length == 0)
                {
                    // A marker after an unterminated string or code block belongs to that token's line.
                }
                else if (previous == null)
                {
                    if (column != 0)
                    {
                        Error(token.Span.Start, token.Span.Length, "The first line must not be indented");
                    }
                }
                else if (depth == 0 && token.IsPunctuation("|") && previous is { } prior && line > LineOf(Math.Max(prior.Span.Start, prior.Span.End - 1))
                    && column > indents.Peek() && (continuationColumn < 0 || column == continuationColumn))
                {
                    // A line that starts with '|' continues the value on the line above, indented
                    // deeper than the line it starts on. After a key's '=', it starts the value.
                    continuationColumn = column;
                    if (prior.IsPunctuation("|"))
                    {
                        Error(token.Span.Start, token.Span.Length, "The line above ends with '|' and this one starts with it; write one '|' between two alternatives, at the end of a line or at the start of the next");
                        previous = token;
                        continue;
                    }

                }
                else if (depth == 0 && previous is { } continued && continued.IsPunctuation("|") && line > LineOf(continued.Span.Start)
                    && column > indents.Peek() && (continuationColumn < 0 || column == continuationColumn))
                {
                    // A value that ends a line with '|' continues on the next line, indented
                    // deeper than the line it starts on, with each of its lines at one column.
                    continuationColumn = column;
                }
                else if (depth == 0 && previous is { } last && line > LineOf(Math.Max(last.Span.Start, last.Span.End - 1)))
                {
                    if (last.IsPunctuation("|"))
                    {
                        // The value's last alternative is missing, or a line of it is out of line.
                        Error(last.Span.Start, last.Span.Length, continuationColumn < 0
                            ? "A value that ends its line with '|' continues on the next line, indented one level deeper than the line it starts on; here its last alternative is missing"
                            : "A value continued after '|' has each of its next lines at one indentation, one level deeper than the line it starts on");
                        result.Add(new Token(TokenKind.Error, "", new TextSpan(last.Span.End, 0)));
                    }

                    // A line that starts with '|' and isn't a value's next line is reported, and skipped.
                    var barred = token.IsPunctuation("|");
                    if (barred)
                    {
                        Error(token.Span.Start, token.Span.Length, column > indents.Peek()
                            ? "A value's lines that start with '|' are at one indentation, deeper than the line the value starts on"
                            : "A line that starts with '|' continues the value on the line above, so it is indented deeper than the line the value starts on");
                    }

                    if (last.IsPunctuation("=") && barred)
                    {
                        // The line that starts with '|' is reported; the value it would start is missing.
                        result.Add(new Token(TokenKind.Error, "", new TextSpan(last.Span.End, 0)));
                    }
                    else if (last.IsPunctuation("=") && beforeLast is { Kind: TokenKind.Keyword })
                    {
                        // A key's value is missing, or its lines that start with '|' are out of line.
                        Error(last.Span.Start, last.Span.Length, $"'{beforeLast.Value.Text}=' ends its line, so its value is on the lines below, each starting with '|' and indented deeper than this line, as in '|System.DateTime.Now'");
                        result.Add(new Token(TokenKind.Error, "", new TextSpan(last.Span.End, 0)));
                    }

                    continuationColumn = -1;
                    var tabbed = _text.IndexOf('\t', lineStarts[line], column) >= 0;
                    if (tabbed)
                    {
                        Error(lineStarts[line], column, "Indent with spaces, not tabs");
                    }

                    if (column > indents.Peek())
                    {
                        indents.Push(column);
                        result.Add(new Token(TokenKind.Indent, "", at));
                        if (barred && !tabbed)
                        {
                            result.Add(new Token(TokenKind.Error, "", at));
                        }
                    }
                    else
                    {
                        while (column < indents.Peek())
                        {
                            indents.Pop();
                            result.Add(new Token(TokenKind.Dedent, "", at));
                        }

                        var misaligned = column != indents.Peek() || barred;
                        if (misaligned && !barred)
                        {
                            Error(token.Span.Start, token.Span.Length, "This line's indentation matches no enclosing line");
                        }

                        result.Add(new Token(TokenKind.Newline, "", at));
                        if (misaligned && !tabbed)
                        {
                            // The line is reported; a Bad token keeps the parser from reporting it again.
                            result.Add(new Token(TokenKind.Error, "", at));
                        }
                    }

                    if (tabbed)
                    {
                        // Its indentation can't be trusted, so the line is reported and skipped.
                        result.Add(new Token(TokenKind.Error, "", at));
                    }
                }

                // A '|' before a value's first alternative starts a line of its own.
                if (token.IsPunctuation("|") && previous is { } opener && line == LineOf(opener.Span.End)
                    && (opener.IsPunctuation("=") || opener.IsPunctuation("(") || opener.IsPunctuation(",") || opener.IsPunctuation("<")))
                {
                    Error(token.Span.Start, token.Span.Length, "A '|' goes between two alternatives; one before the first starts the next line, after a '=' that ends its line");
                }

                // A value has no spaces around a '|' outside brackets.
                if (depth == 0 && angles == 0 && previous is { } before && line == LineOf(before.Span.End)
                    && before.Span.End < token.Span.Start && (token.IsPunctuation("|") || before.IsPunctuation("|")) && token.Kind != TokenKind.Error)
                {
                    Error(before.Span.End, token.Span.Start - before.Span.End, "A value has no spaces outside brackets; write its alternatives with '|' and nothing between, as in 'public|internal'");
                }

                if (token.IsPunctuation("<"))
                {
                    angles++;
                }
                else if (token.IsPunctuation(">") && angles > 0)
                {
                    angles--;
                }

                if (token.IsPunctuation("("))
                {
                    depth++;
                }
                else if (token.IsPunctuation(")") && depth > 0)
                {
                    depth--;
                }

                result.Add(token);
                beforeLast = previous;
                previous = token;
            }

            if (previous is { } final && final.IsPunctuation("|") && depth == 0)
            {
                Error(final.Span.Start, final.Span.Length, "A value that ends its line with '|' continues on the next line, indented one level deeper than the line it starts on; here its last alternative is missing");
                result.Add(new Token(TokenKind.Error, "", new TextSpan(final.Span.End, 0)));
            }

            var end = new TextSpan(_text.Length, 0);
            while (indents.Count > 1)
            {
                indents.Pop();
                result.Add(new Token(TokenKind.Dedent, "", end));
            }

            result.Add(new Token(TokenKind.EndOfFile, "", end));
            return result.ToImmutable();
        }

        private void LexWord()
        {
            var start = _pos;
            var verbatim = Current == '@';
            if (verbatim)
            {
                _pos++;
            }

            if (!(Current == '_' || char.IsLetter(Current)))
            {
                Error(start, 1, "Expected an identifier after '@'");
                Add(TokenKind.Error, "@", start);
                return;
            }

            while (Current == '_' || char.IsLetterOrDigit(Current))
            {
                _pos++;
            }

            var word = _text.Substring(start, _pos - start);
            if (verbatim)
            {
                Add(TokenKind.Identifier, word.Substring(1), start);
            }
            else
            {
                Add(NosfyLexer.IsKeyword(word) ? TokenKind.Keyword : TokenKind.Identifier, word, start);
            }
        }

        private void LexString()
        {
            var start = _pos;
            _pos++;
            var value = new StringBuilder();
            while (true)
            {
                if (_pos >= _text.Length || Current == '\n')
                {
                    // The string takes the rest of the line. A Bad token after it keeps the parser
                    // from reporting the line again.
                    Error(start, _pos - start, "Unterminated string");
                    Add(TokenKind.String, value.ToString(), start);
                    Add(TokenKind.Error, "", _pos);
                    return;
                }

                if (Current == '"')
                {
                    _pos++;
                    break;
                }

                if (Current == '\\')
                {
                    if (_pos + 1 >= _text.Length || Peek(1) == '\n' || Peek(1) == '\r')
                    {
                        // A backslash can't escape the end of the line: the string is unterminated.
                        _pos++;
                        continue;
                    }

                    var escaped = Peek(1);
                    switch (escaped)
                    {
                        case '"': value.Append('"'); break;
                        case '\\': value.Append('\\'); break;
                        case 'n': value.Append('\n'); break;
                        case 't': value.Append('\t'); break;
                        default:
                            Error(_pos, 2, $"Invalid escape sequence '\\{escaped}'");
                            break;
                    }

                    _pos += 2;
                    continue;
                }

                value.Append(Current);
                _pos++;
            }

            Add(TokenKind.String, value.ToString(), start);
        }

        /// <summary>
        /// A code block runs from ``` to the first line whose only non-whitespace text
        /// is ```. The closing fence's indentation is removed from every content line.
        /// </summary>
        private void LexCodeBlock()
        {
            var start = _pos;
            var lineEnd = _text.IndexOf('\n', _pos);
            var info = _text.Substring(_pos + 3, (lineEnd < 0 ? _text.Length : lineEnd) - _pos - 3).Trim();
            var lineStart = start == 0 ? 0 : _text.LastIndexOf('\n', start - 1) + 1;
            if (!IsLanguageName(info) || lineStart == _strayFenceLine)
            {
                // Not an opening fence: a stray ``` with more of the line after it, or a closing
                // ``` on the same line as one. Lexing on keeps the rest of the file out of a code
                // block that was never meant.
                Error(start, 3, "A code block's opening ``` ends its line; the code starts on the next line");
                _strayFenceLine = lineStart;
                _pos += 3;
                Add(TokenKind.Error, "```", start);
                return;
            }

            if (lineEnd < 0)
            {
                Error(start, 3, "Unterminated code block");
                _pos = _text.Length;
                Add(TokenKind.CodeBlock, "", start);
                Add(TokenKind.Error, "", _pos);
                return;
            }

            if (info.Length > 0 && info != "csharp" && info != "cs")
            {
                Error(_pos + 3, info.Length, $"Unexpected code block language '{info}'; use csharp or cs");
            }

            var lines = new List<string>();
            lineStart = lineEnd + 1;
            while (true)
            {
                if (lineStart >= _text.Length)
                {
                    // A Bad token after the block keeps the parser from reporting its line again.
                    Error(start, 3, "Unterminated code block; close it with ``` on a line of its own");
                    _pos = _text.Length;
                    Add(TokenKind.CodeBlock, Dedent(lines, 0), start);
                    Add(TokenKind.Error, "", _pos);
                    return;
                }

                var end = _text.IndexOf('\n', lineStart);
                if (end < 0)
                {
                    end = _text.Length;
                }

                var line = _text.Substring(lineStart, end - lineStart).TrimEnd('\r');
                if (line.Trim() == "```")
                {
                    var indent = line.Length - line.TrimStart().Length;
                    _pos = lineStart + line.IndexOf("```", System.StringComparison.Ordinal) + 3;
                    Add(TokenKind.CodeBlock, Dedent(lines, indent), start);
                    return;
                }

                lines.Add(line);
                lineStart = end + 1;
            }
        }

        /// <summary>Whether a token, whitespace or a comment starts at the current position.</summary>
        private bool StartsToken()
        {
            var c = Current;
            return char.IsWhiteSpace(c) || char.IsLetterOrDigit(c) || c == '@' || c == '_' || c == '"' || c == '`'
                || StartsWith("//") || StartsWith("/*") || StartsWith("```") || MatchPunctuation() != null;
        }

        /// <summary>Empty, or one word that could name a language (csharp, cs, or a mistake such as python).</summary>
        private static bool IsLanguageName(string info) => info.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '+' || c == '#');

        private static string Dedent(List<string> lines, int indent)
        {
            var result = new StringBuilder();
            foreach (var line in lines)
            {
                var remove = 0;
                while (remove < indent && remove < line.Length && (line[remove] == ' ' || line[remove] == '\t'))
                {
                    remove++;
                }

                result.Append(line, remove, line.Length - remove).Append('\n');
            }

            return result.ToString();
        }
    }
}
