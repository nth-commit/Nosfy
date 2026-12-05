using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Text;
using Rules.Compiler.Language;

namespace Rules.Compiler.Tests
{
    /// <summary>
    /// The selectors and rules of the aspirational samples that the compiler supports, cut out
    /// of their file with its header, usings and preludes, pass their examples. Each roadmap
    /// step adds the rules it turns on. Fixes the compiler doesn't support yet are left out, with
    /// the examples inside them, so a rule's detection and its supported fixes are checked before then.
    /// </summary>
    public class SampleRuleTests
    {
        public static TheoryData<string, string> Supported => new TheoryData<string, string>
        {
            { "samples/Architecture.rules", "Controller DataAccess Handler Infrastructure ARCH001 ARCH002 ARCH003 ARCH004 ARCH005" },
            { "samples/Style.rules", "TestMethod Awaitable STYLE001 STYLE002 STYLE003 STYLE004 STYLE005 STYLE006 STYLE007 STYLE008 STYLE009 STYLE010" },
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
            var examples = Parser.Parse(slice).RuleSet.Items.Sum(i => i.Value switch
            {
                SelectorSyntax selector => selector.Examples.Length,
                RuleSyntax rule => rule.Bodies.Sum(b => b.Examples.Length + b.Fixes.Sum(f => f.Examples.Length)),
                _ => 0,
            });
            Assert.Equal(examples, result.Passed);
        }

        /// <summary>
        /// The file's header and usings, its preludes and target, and the named selectors and
        /// rules, without the fixes the compiler doesn't support.
        /// </summary>
        private static string Slice(string text, ImmutableHashSet<string> names)
        {
            var syntax = Parser.Parse(text).RuleSet;
            var declared = syntax.Selectors.Select(f => f.Name.Value).Concat(syntax.Rules.Select(r => r.Id.Value));
            Assert.Empty(names.Except(declared));

            var header = text.Substring(0, syntax.Items[0].Span.Start);
            var kept = syntax.Items
                .Where(i => i.Value switch
                {
                    SelectorSyntax selector => names.Contains(selector.Name.Value),
                    RuleSyntax rule => names.Contains(rule.Id.Value),
                    _ => true,
                })
                .Select(i => text.Substring(i.Span.Start, i.Span.Length));
            return WithoutUnsupportedFixes(header + string.Join("\n\n", kept) + "\n");
        }

        /// <summary>
        /// Removes each fix with a RULES002 error, with the examples inside it, until no fix has one.
        /// </summary>
        private static string WithoutUnsupportedFixes(string text)
        {
            while (true)
            {
                var (_, diagnostics) = GeneratorTests.GenerateText("Slice.rules", text);
                var unsupported = diagnostics.Where(d => d.Id == "RULES002").Select(d => d.Location.SourceSpan).ToList();
                var bodies = Parser.Parse(text).RuleSet.Rules.SelectMany(rule => rule.Content switch
                {
                    RuleBodySyntax body => new[] { body },
                    RuleCasesSyntax cases => cases.Cases.Select(c => c.Body).ToArray(),
                });

                var cuts = new List<TextSpan>();
                foreach (var body in bodies)
                {
                    cuts.AddRange(body.Fixes.Where(f => unsupported.Any(u => f.Span.Contains(u))).Select(f => f.Span));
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
