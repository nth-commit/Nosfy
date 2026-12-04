using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Rules.Compiler.Generation;
using Rules.Compiler.Language;

namespace Rules.Compiler.Tests
{
    /// <summary>
    /// Breaks the sample rules files in many small ways and compiles each copy. A broken
    /// file must end in diagnostics that point into the file, never in an exception; a
    /// file that still compiles must produce C# that parses.
    /// </summary>
    public class RobustnessTests
    {
        /// <summary>Tokens a person might type by mistake, swapped in for each real token.</summary>
        private static readonly string[] Junk =
        {
            "(", ")", "<", ">", ",", ".", "*", "**", "=", "or", "not", "in", "at", "to", "either", "case",
            "forbid", "rule", "fix", "example", "message", "\"x\"", "```", "@", "@forbid", "Foo", "Foo.Bar",
            "42", "\"{", "/*", "//", "\\", "#",
        };

        public static TheoryData<string> Samples => new TheoryData<string>
        {
            "samples/Architecture.rules",
            "samples/Style.rules",
            "samples/Minimal/Rules/Minimal.rules",
        };

        [Theory]
        [MemberData(nameof(Samples))]
        public void Truncated_files_report_errors(string path) =>
            AssertAllHandled(path, Truncations(Repository.Read(path)));

        [Theory]
        [MemberData(nameof(Samples))]
        public void Files_with_a_line_removed_duplicated_or_reindented_report_errors(string path) =>
            AssertAllHandled(path, LineEdits(Repository.Read(path)));

        [Theory]
        [MemberData(nameof(Samples))]
        public void Files_with_a_token_removed_or_replaced_report_errors(string path) =>
            AssertAllHandled(path, TokenEdits(Repository.Read(path)));

        private static void AssertAllHandled(string path, IEnumerable<(string Edit, string Text)> mutants)
        {
            var problems = new List<string>();
            var count = 0;
            foreach (var (edit, text) in mutants)
            {
                count++;
                if (Check(text) is { } problem)
                {
                    problems.Add($"{edit}: {problem}");
                }
            }

            Assert.True(count > 0);
            Assert.True(problems.Count == 0, $"{problems.Count} of {count} edits to {path} went wrong:\n" + string.Join("\n", problems.Take(25)));
        }

        /// <returns>What went wrong, or null when the compiler handled the text.</returns>
        private static string? Check(string text)
        {
            CompileResult result;
            try
            {
                result = RulesGenerator.Compile("Test.rules", text);
            }
            catch (Exception e)
            {
                return $"{e.GetType().Name}: {e.Message} at {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}";
            }

            foreach (var diagnostic in result.Diagnostics)
            {
                if (diagnostic.Span.Start < 0 || diagnostic.Span.End > text.Length)
                {
                    return $"{diagnostic.Descriptor.Id} span {diagnostic.Span} is outside the file (length {text.Length}): {diagnostic.Message}";
                }

                // RULES004 is the generator's catch-all for a crash; a message with a stack frame leaks one too.
                if (string.IsNullOrWhiteSpace(diagnostic.Message) || diagnostic.Descriptor.Id == "RULES004" || diagnostic.Message.Contains("   at "))
                {
                    return $"{diagnostic.Descriptor.Id} has an unhelpful message: '{diagnostic.Message}'";
                }
            }

            // One error per mistake: a line reports at most one syntax error. A missing header
            // is a mistake of its own, reported on whatever line comes first.
            var lineStarts = LineStarts(text);
            var crowded = result.Diagnostics
                .Where(d => d.Descriptor.Id == "RULES001" && !d.Message.StartsWith("Expected 'namespace'", StringComparison.Ordinal))
                .GroupBy(d => LineOf(lineStarts, d.Span.Start))
                .FirstOrDefault(g => g.Count() > 1);
            if (crowded != null)
            {
                return $"line {crowded.Key + 1} has {crowded.Count()} syntax errors: " + string.Join(" | ", crowded.Select(d => d.Message));
            }

            if (result.RuleSet == null)
            {
                return result.HasErrors ? null : "no rule set, but no error either";
            }

            string source;
            try
            {
                source = Emitter.Emit(result.RuleSet);
            }
            catch (Exception e)
            {
                return $"Emitter threw {e.GetType().Name}: {e.Message}";
            }

            var errors = CSharpSyntaxTree.ParseText(source).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            return errors.Count == 0 ? null : "generated C# doesn't parse: " + errors[0];
        }

        private static List<int> LineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    starts.Add(i + 1);
                }
            }

            return starts;
        }

        private static int LineOf(List<int> lineStarts, int offset)
        {
            var index = lineStarts.BinarySearch(offset);
            return index >= 0 ? index : ~index - 1;
        }

        private static IEnumerable<(string, string)> Truncations(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                yield return ($"truncated at {i}", text.Substring(0, i));
            }
        }

        private static IEnumerable<(string, string)> LineEdits(string text)
        {
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                yield return ($"line {i + 1} removed", Join(lines.Take(i).Concat(lines.Skip(i + 1))));
                yield return ($"line {i + 1} duplicated", Join(lines.Take(i + 1).Concat(lines.Skip(i))));
                yield return ($"line {i + 1} indented 2 more", Join(Replace(lines, i, "  " + line)));
                yield return ($"line {i + 1} indented 4 more", Join(Replace(lines, i, "    " + line)));
                yield return ($"line {i + 1} with a tab", Join(Replace(lines, i, "\t" + line)));
                if (line.StartsWith("    ", StringComparison.Ordinal))
                {
                    yield return ($"line {i + 1} indented 4 less", Join(Replace(lines, i, line.Substring(4))));
                    yield return ($"line {i + 1} indented 1 less", Join(Replace(lines, i, line.Substring(1))));
                }
            }
        }

        private static IEnumerable<(string, string)> TokenEdits(string text)
        {
            var tokens = Lexer.Lex(text, new List<RulesDiagnostic>())
                .Where(t => t.Span.Length > 0)
                .ToList();
            foreach (var token in tokens)
            {
                var before = text.Substring(0, token.Span.Start);
                var after = text.Substring(token.Span.End);
                var where = $"token '{Shorten(text.Substring(token.Span.Start, token.Span.Length))}' at {token.Span.Start}";
                yield return ($"{where} removed", before + after);
                foreach (var junk in Junk)
                {
                    yield return ($"{where} replaced by {junk}", before + junk + after);
                }
            }
        }

        private static string[] Replace(string[] lines, int index, string line)
        {
            var copy = (string[])lines.Clone();
            copy[index] = line;
            return copy;
        }

        private static string Join(IEnumerable<string> lines) => string.Join("\n", lines);

        private static string Shorten(string s) => s.Length <= 20 ? s.Replace("\n", "\\n") : s.Substring(0, 20).Replace("\n", "\\n") + "…";
    }
}
