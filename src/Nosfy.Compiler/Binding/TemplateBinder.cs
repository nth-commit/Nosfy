using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Expands the templates of fixes into C#, and reports the C# errors in them where they are
    /// in the rules file.
    /// </summary>
    internal sealed class TemplateBinder : SectionBinder
    {
        /// <summary>Stand-ins for placeholders while a template is checked as C#; each is an identifier, so the C# still parses.</summary>
        public const string NameStandIn = "__rules_name__";
        private const string SymbolStandIn = "__rules_symbol__";
        private const string MemberStandIn = "__rules_member__";

        public TemplateBinder(BindSession session)
            : base(session)
        {
        }

        /// <summary>A template's checked text as the format the engine fills: {0} {name}, {1} {symbol}, {2} {member}.</summary>
        public static string ToFormat(string text) =>
            text.Replace("{", "{{").Replace("}", "}}")
                .Replace(NameStandIn, "{0}").Replace(SymbolStandIn, "{1}").Replace(MemberStandIn, "{2}");

        private static string StandIn(string placeholder) => placeholder switch
        {
            "name" => NameStandIn,
            "symbol" => SymbolStandIn,
            _ => MemberStandIn,
        };

        /// <summary>A template's C#, written out.</summary>
        public Bound<TemplateCode> Expand(Token template)
        {
            var code = new TemplateCode();
            return ExpandTemplate(template, template.Text, 0, code, nested: false, out _) is { } problem
                ? Fail<TemplateCode>(problem)
                : Bound<TemplateCode>.Of(code);
        }

        /// <summary>
        /// Each C# error from parsing a template's code, under its own C# ID, at its place in the
        /// template.
        /// </summary>
        /// <param name="before">How many characters the parsed text has ahead of the template's code, such as an opening bracket.</param>
        /// <param name="length">The template code's length; the parsed text may go on after it.</param>
        /// <param name="map">For each character of the template's code, its offset in the template's value.</param>
        public IReadOnlyList<Problem> CSharpErrors(
            Token template,
            IEnumerable<(string Id, string Message, TextSpan Span, Microsoft.CodeAnalysis.DiagnosticSeverity Severity)> diagnostics,
            int before,
            int length,
            int[] map) =>
            diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(error => new Problem(Stage.Semantic, TemplatePlace(template, error.Span, before, length, map), error.Message, true, error.Id))
                .ToList();

        /// <summary>
        /// Each interpolation hole that starts with `global::`. C# reads the hole's first ':' as
        /// the start of its format, so `{global::System.DateTime.UtcNow}` is the name `global`
        /// with a format, and the fix would write code that doesn't compile.
        /// </summary>
        public IReadOnlyList<Problem> GlobalInInterpolation(Token template, Microsoft.CodeAnalysis.SyntaxNode root, int before, int length, int[] map) =>
            root.DescendantNodes()
                .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InterpolationSyntax>()
                .Where(hole => hole.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax { Identifier.Text: "global" }
                    && hole.FormatClause is { } format
                    && format.FormatStringToken.Text.StartsWith(":", System.StringComparison.Ordinal))
                .Select(hole => Error(
                    TemplatePlace(template, TextSpan.FromBounds(hole.Expression.SpanStart, hole.FormatClause!.Span.End), before, length, map),
                    "In an interpolation hole, C# reads the first ':' of 'global::' as the start of a format; put the expression in parentheses, as in {{(global::System.DateTime.UtcNow)}}"))
                .ToList();

        /// <summary>
        /// The place in the rules file of a span in text parsed from a template's code; the whole
        /// template without the file's text.
        /// </summary>
        /// <param name="before">How many characters the parsed text has ahead of the template's code.</param>
        public TextSpan TemplatePlace(Token template, TextSpan span, int before, int length, int[] map)
        {
            var start = ValueOffset(span.Start - before, length, map);
            var end = Math.Max(start, ValueOffset(span.End - before, length, map));
            return FileOffset(template, start) is { } from && FileOffset(template, end) is { } to
                ? TextSpan.FromBounds(from, Math.Max(from, to))
                : template.Span;
        }

        /// <summary>
        /// The offset in a template's value of an offset in its code. An offset past the code's
        /// end is just after its last character; one before its start is its first.
        /// </summary>
        private static int ValueOffset(int offset, int length, int[] map)
        {
            if (length == 0)
            {
                return 0;
            }

            return offset <= 0 ? map[0] : offset >= length ? map[length - 1] + 1 : map[offset];
        }

        /// <summary>
        /// The offset in the rules file of an offset in a template token's value: a string's
        /// escapes take two characters, and a code block's lines keep their indentation. Null
        /// without the file's text.
        /// </summary>
        private int? FileOffset(Token template, int valueOffset)
        {
            if (Session.Source == null)
            {
                return null;
            }

            if (template.Kind == TokenKind.CodeBlock)
            {
                var line = 0;
                var lineStart = 0;
                for (var i = 0; i < valueOffset && i < template.Text.Length; i++)
                {
                    if (template.Text[i] == '\n')
                    {
                        line++;
                        lineStart = i + 1;
                    }
                }

                return CodeBlocks.ToFile(Session.Source, template.Span, new LinePosition(line, valueOffset - lineStart));
            }

            // Inline code: after its opening backtick, one value character is one source character.
            if (template.Kind is TokenKind.InlineCode or TokenKind.AttributeCode)
            {
                return Math.Min(template.Span.Start + 1 + valueOffset, Math.Max(template.Span.Start, template.Span.End - 1));
            }

            // A string: after its opening quote, one value character is one source character, or
            // two for an escape. The end of the value is the closing quote.
            var position = template.Span.Start + 1;
            for (var i = 0; i < valueOffset && position < template.Span.End; i++)
            {
                position += Session.Source[position] == '\\' && position + 1 < template.Span.End ? 2 : 1;
            }

            return Math.Min(position, Math.Max(template.Span.Start, template.Span.End - 1));
        }

        /// <summary>A template's C# as it is written out, with each character's offset in the template's value.</summary>
        public sealed class TemplateCode
        {
            private readonly StringBuilder _text = new StringBuilder();
            private readonly List<int> _map = new List<int>();

            /// <summary>Whether the template writes a $todo.</summary>
            public bool HasTodo { get; set; }

            public void Append(char c, int at)
            {
                _text.Append(c);
                _map.Add(at);
            }

            /// <summary>Text the template doesn't spell out, such as a TODO marker comment, placed at <paramref name="at"/>.</summary>
            public void Append(string text, int at)
            {
                foreach (var c in text)
                {
                    Append(c, at);
                }
            }

            public void Append(TemplateCode code)
            {
                HasTodo |= code.HasTodo;
                var (text, map) = code.Trimmed();
                for (var i = 0; i < text.Length; i++)
                {
                    Append(text[i], map[i]);
                }
            }

            /// <summary>The code without the white space at either end, and its offsets.</summary>
            public (string Text, int[] Map) Trimmed()
            {
                var text = _text.ToString();
                var start = text.Length - text.TrimStart().Length;
                var length = text.Trim().Length;
                return (text.Substring(start, length), _map.Skip(start).Take(length).ToArray());
            }
        }

        /// <summary>The placeholders a template's C# may name: the flagged symbol's simple name, the symbol, and the member around the occurrence.</summary>
        private static readonly string[] TemplatePlaceholders = { "name", "symbol", "member" };

        /// <summary>The placeholders a $todo's note may name: the message's.</summary>
        private static readonly string[] NotePlaceholders = { "name", "symbol", "member" };

        /// <summary>
        /// Writes template text as C#, from <paramref name="start"/>: `{{` and `}}` as braces, and
        /// each `$todo("note")` or `$todo("note", code)` as a comment `/* TODO(RuleId): note */`
        /// before the code. Any other `$` is C#. Parentheses nest; with <paramref name="nested"/>,
        /// an unmatched `)` ends the text, and <paramref name="end"/> is where.
        /// </summary>
        /// <returns>The error that stopped it; null when it read to the end.</returns>
        private Problem? ExpandTemplate(Token template, string text, int start, TemplateCode code, bool nested, out int end)
        {
            var depth = 0;
            for (var i = start; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    if (depth == 0 && nested)
                    {
                        end = i;
                        return null;
                    }

                    depth--;
                }
                else if (c == '{' || c == '}')
                {
                    if (Brace(template, text, i, TemplatePlaceholders, "a fix template", out var next, out var placeholder) is { } braceError)
                    {
                        end = i;
                        return braceError;
                    }

                    if (placeholder != null)
                    {
                        code.Append(StandIn(placeholder), i);
                    }
                    else
                    {
                        code.Append(c, i);
                    }

                    i = next;
                    continue;
                }
                else if (c == '$' && string.CompareOrdinal(text, i, "$todo(", 0, 6) == 0)
                {
                    if (ExpandTodo(template, text, i + 6, code, out i) is { } todoError)
                    {
                        end = i;
                        return todoError;
                    }

                    continue;
                }

                code.Append(c, i);
            }

            end = text.Length;
            return nested ? Error(template.Span, "This template's $todo( has no closing ')'") : null;
        }

        /// <summary>
        /// A brace in template text at <paramref name="at"/>: `{{` or `}}` is a brace of its own,
        /// and `{name}` one of <paramref name="placeholders"/>, given in <paramref name="placeholder"/>.
        /// <paramref name="next"/> is the last character read. Anything else is an error, returned.
        /// </summary>
        private Problem? Brace(Token template, string text, int at, string[] placeholders, string where, out int next, out string? placeholder)
        {
            var c = text[at];
            next = at + 1;
            placeholder = null;
            if (next < text.Length && text[next] == c)
            {
                return null;
            }

            var close = c == '{' ? text.IndexOf('}', at + 1) : -1;
            var name = close > at ? text.Substring(at + 1, close - at - 1) : "";
            if (name.Length > 0 && name.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
            {
                if (placeholders.Contains(name))
                {
                    placeholder = name;
                    next = close;
                    return null;
                }

                var names = placeholders.Select(p => $"{{{p}}}").ToList();
                var known = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " or " + names[names.Count - 1];
                return Error(TemplateSpan(template, at, close + 1), $"Unknown placeholder '{{{name}}}' in {where}; use {known}, and '{{{{' and '}}}}' for braces of their own");
            }

            return Error(TemplateSpan(template, at, at + 1), c == '{'
                ? $"A '{{' in {where} starts a placeholder; write '{{{{' for a brace of its own"
                : $"Write '}}}}' for a '}}' of its own in {where}");
        }

        /// <summary>The place in the rules file of a span of a template token's value; the whole template without the file's text.</summary>
        private TextSpan TemplateSpan(Token template, int start, int end) =>
            FileOffset(template, start) is { } from && FileOffset(template, Math.Max(start, end)) is { } to
                ? TextSpan.FromBounds(from, Math.Max(from, to))
                : template.Span;

        /// <summary>`$todo("note")` or `$todo("note", code)`, from just after `$todo(`; <paramref name="end"/> is at its `)`.</summary>
        /// <returns>The error that stopped it; null when it read the whole $todo.</returns>
        private Problem? ExpandTodo(Token template, string text, int start, TemplateCode code, out int end)
        {
            var dollar = start - 6;
            end = start;
            var i = start;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            var note = new StringBuilder();
            var closed = false;
            if (i < text.Length && text[i] == '"')
            {
                for (i++; i < text.Length; i++)
                {
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        note.Append(text[++i]);
                    }
                    else if (text[i] == '"')
                    {
                        closed = true;
                        i++;
                        break;
                    }
                    else if (text[i] == '{' || text[i] == '}')
                    {
                        if (Brace(template, text, i, NotePlaceholders, "a $todo's note", out var next, out var placeholder) is { } braceError)
                        {
                            end = i;
                            return braceError;
                        }

                        note.Append(placeholder != null ? StandIn(placeholder) : text[i].ToString());
                        i = next;
                    }
                    else
                    {
                        note.Append(text[i]);
                    }
                }
            }

            if (!closed || note.ToString().Trim().Length == 0 || note.ToString().Contains("*/") || note.ToString().Contains("\n"))
            {
                return Error(template.Span, "A $todo starts with its note in quotes, on one line and without '*/', as in $todo(\"Translate the settings\")");
            }

            code.Append($"/* TODO({Session.RuleId}): {note.ToString().Trim()} */", dollar);
            code.HasTodo = true;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            if (i < text.Length && text[i] == ',')
            {
                code.Append(' ', i);
                var inner = new TemplateCode();
                if (ExpandTemplate(template, text, i + 1, inner, nested: true, out end) is { } innerError)
                {
                    return innerError;
                }

                code.Append(inner);
                return null;
            }

            if (i < text.Length && text[i] == ')')
            {
                end = i;
                return null;
            }

            return Error(template.Span, "A $todo's note is followed by ')' or by ', ' and the code to start from");
        }
    }
}
