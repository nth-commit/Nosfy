using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// The listed selectors, typesets and rules of the samples, each cut out of its file with the header,
    /// usings and preludes, pass their examples. Fixes the compiler doesn't support are left out,
    /// with the examples inside them, so a rule's detection and its supported fixes are checked
    /// on their own.
    /// </summary>
    public class SampleRuleTests
    {
        public static TheoryData<string, string> Supported => new TheoryData<string, string>
        {
            { "samples/Architecture.nosfy", "Controller DataAccess Handler Infrastructure ARCH001 ARCH002 ARCH003 ARCH004 ARCH005 ARCH006 ARCH007" },
            { "samples/Style.nosfy", "TestMethod Awaitable STYLE001 STYLE002 STYLE003 STYLE004 STYLE005 STYLE006 STYLE007 STYLE008 STYLE009 STYLE010" },
            { "samples/Json.nosfy", "JSON001" },
        };

        [Theory]
        [MemberData(nameof(Supported))]
        public async Task Supported_items_pass_their_examples(string path, string items)
        {
            var text = Repository.Read(path);
            var slice = Slice(text, items.Split(' ').ToImmutableHashSet());

            var code = GeneratorTests.ProjectCode(path);
            var (_, diagnostics) = GeneratorTests.GenerateText(path, slice, code);
            Assert.Empty(diagnostics.Select(d => d.ToString()));

            var analyzer = GeneratorTests.BuildAnalyzerFromText(path, slice, code);
            var result = await new ExampleRunner.ExampleRunner(ImmutableArray.Create(analyzer)).RunFileAsync(path, slice);

            Assert.Empty(result.Failures.Select(f => f.ToString()));
            var examples = Parser.Parse(slice).File.Items.Sum(i => i.Choice?.Value switch
            {
                NosfyGrammar.SelectorSyntax selector => selector.Examples.Count,
                NosfyGrammar.TypesetSyntax typeset => typeset.Examples.Count,
                NosfyGrammar.RuleSyntax rule => rule.Bodies.Sum(b => b.Examples.Count + b.Fixes.Sum(f => f.FixBody?.FixExamples.Count ?? 0)),
                _ => 0,
            });
            Assert.Equal(examples, result.Passed);
        }

        /// <summary>
        /// The file's header and usings, its preludes and target, and the named selectors,
        /// typesets and rules, without the fixes the compiler doesn't support.
        /// </summary>
        private static string Slice(string text, ImmutableHashSet<string> names)
        {
            var syntax = Parser.Parse(text).File;
            var declared = syntax.Selectors.Select(f => f.Identifier!.Text).Concat(syntax.Typesets.Select(t => t.Identifier!.Text)).Concat(syntax.Rules.Select(r => r.Identifier!.Text));
            Assert.Empty(names.Except(declared));

            var header = text.Substring(0, syntax.Items[0].Node.Span.Start);
            var kept = syntax.Items
                .Where(i => i.Choice?.Value switch
                {
                    NosfyGrammar.SelectorSyntax selector => names.Contains(selector.Identifier!.Text),
                    NosfyGrammar.TypesetSyntax typeset => names.Contains(typeset.Identifier!.Text),
                    NosfyGrammar.RuleSyntax rule => names.Contains(rule.Identifier!.Text),
                    _ => true,
                })
                .Select(i => text.Substring(i.Node.Span.Start, i.Node.Span.Length));
            return WithoutUnsupportedFixes(header + string.Join("\n\n", kept) + "\n");
        }

        /// <summary>
        /// Removes each fix with a NOSFY002 error, with the examples inside it, until no fix has one.
        /// </summary>
        private static string WithoutUnsupportedFixes(string text)
        {
            while (true)
            {
                var (_, diagnostics) = GeneratorTests.GenerateText("Slice.nosfy", text);
                var unsupported = diagnostics.Where(d => d.Id == "NOSFY002").Select(d => d.Location.SourceSpan).ToList();
                var bodies = Parser.Parse(text).File.Rules.SelectMany(rule => rule.Bodies);

                var cuts = new List<TextSpan>();
                foreach (var body in bodies)
                {
                    cuts.AddRange(body.Fixes.Select(f => (TextSpan)f.Node.Span).Where(span => unsupported.Any(u => span.Contains(u))));
                }

                if (cuts.Count == 0)
                {
                    return text;
                }

                foreach (var span in cuts.OrderByDescending(span => span.Start))
                {
                    text = text.Remove(span.Start, span.Length);
                }
            }
        }
    }
}
