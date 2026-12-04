using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Rules.Compiler.Language;

namespace Rules.Compiler.Tests
{
    /// <summary>
    /// The selectors and rules of the aspirational samples that the compiler supports, cut out
    /// of their file with its header, usings and preludes, pass their examples. Each roadmap
    /// step adds the rules it turns on. Fixes and fix examples are left out until the compiler
    /// generates fixes (roadmap step 6), so a rule's detection can be checked before then.
    /// </summary>
    public class SampleRuleTests
    {
        public static TheoryData<string, string> Supported => new TheoryData<string, string>
        {
            { "samples/architecture.rules", "Controller DataAccess Handler Infrastructure ARCH001 ARCH003 ARCH004" },
        };

        [Theory]
        [MemberData(nameof(Supported))]
        public async Task Supported_items_pass_their_examples(string path, string items)
        {
            var text = Repository.Read(path);
            var slice = Slice(text, items.Split(' ').ToImmutableHashSet());

            var (_, diagnostics) = GeneratorTests.GenerateText(path, slice);
            Assert.Empty(diagnostics.Select(d => d.ToString()));

            var analyzer = GeneratorTests.BuildAnalyzerFromText(path, slice);
            var result = await new ExampleRunner.ExampleRunner(ImmutableArray.Create(analyzer)).RunFileAsync(path, slice);

            Assert.Empty(result.Failures.Select(f => f.ToString()));
            var examples = Parser.Parse(slice).RuleSet.Items.Sum(i => i.Value switch
            {
                SelectorSyntax selector => selector.Examples.Length,
                RuleSyntax rule => rule.Bodies.Sum(b => b.Examples.Length),
                _ => 0,
            });
            Assert.Equal(examples, result.Passed);
        }

        /// <summary>The file's header and usings, its preludes and examples target, and the named selectors and rules, without fixes.</summary>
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
                .Select(i => i.Value is RuleSyntax rule ? WithoutFixes(text, rule) : text.Substring(i.Span.Start, i.Span.Length));
            return header + string.Join("\n\n", kept) + "\n";
        }

        private static string WithoutFixes(string text, RuleSyntax rule)
        {
            var bodies = rule.Content switch
            {
                RuleBodySyntax body => new[] { body },
                RuleCasesSyntax cases => cases.Cases.Select(c => c.Body).ToArray(),
            };

            var cuts = bodies
                .SelectMany(b => b.Fixes.Select(f => f.Span).Concat(b.Examples.Where(e => e.Value is FixExampleSyntax).Select(e => e.Span)))
                .OrderByDescending(span => span.Start);
            var result = text.Substring(rule.Span.Start, rule.Span.Length);
            foreach (var span in cuts)
            {
                result = result.Remove(span.Start - rule.Span.Start, span.Length);
            }

            return result;
        }
    }
}
