using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Rules.Compiler.Language;

namespace Rules.Compiler.Tests
{
    /// <summary>
    /// The filters and rules of the aspirational samples that the compiler supports, cut out
    /// of their file with its header, usings and preludes, pass their examples. Each roadmap
    /// step adds the rules it turns on.
    /// </summary>
    public class SampleRuleTests
    {
        public static TheoryData<string, string> Supported => new TheoryData<string, string>
        {
            { "samples/architecture.rules", "Controller DataAccess Handler ARCH001" },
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
                FilterSyntax filter => filter.Examples.Length,
                RuleSyntax rule => rule.Bodies.Sum(b => b.Examples.Length),
                _ => 0,
            });
            Assert.Equal(examples, result.Passed);
        }

        /// <summary>The file's header and usings, its preludes and examples target, and the named filters and rules.</summary>
        private static string Slice(string text, ImmutableHashSet<string> names)
        {
            var syntax = Parser.Parse(text).RuleSet;
            var declared = syntax.Filters.Select(f => f.Name.Value).Concat(syntax.Rules.Select(r => r.Id.Value));
            Assert.Empty(names.Except(declared));

            var header = text.Substring(0, syntax.Items[0].Span.Start);
            var kept = syntax.Items
                .Where(i => i.Value switch
                {
                    FilterSyntax filter => names.Contains(filter.Name.Value),
                    RuleSyntax rule => names.Contains(rule.Id.Value),
                    _ => true,
                })
                .Select(i => text.Substring(i.Span.Start, i.Span.Length));
            return header + string.Join("\n\n", kept) + "\n";
        }
    }
}
