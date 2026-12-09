using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Nosfy.Compiler.Generation;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// What a fix offers beyond what an example shows: an example applies only a fix's first
    /// code action, never runs fix-all, and never tries a fix on a TODO marker.
    /// </summary>
    public class DerivedFixTests
    {
        [Fact]
        public async Task A_test_with_several_alternatives_offers_a_rename_to_each()
        {
            const string rules = @"namespace Contoso.Checks

rule TST001 ""Flags read as questions""
    effect
        require prefix (""Is"" or ""Has"" or ""Can"") case pascal
        when
            property
            returns bool

    fix ""Rename to {expected}""
";
            var offered = await OfferedAsync(rules, ("Order.cs", "public class Order { public bool Shipped { get; set; } }"));

            Assert.Equal(
                new[] { ("Rename to IsShipped", "TST001.1.1"), ("Rename to HasShipped", "TST001.1.1/2"), ("Rename to CanShipped", "TST001.1.1/3") },
                offered);
        }

        [Fact]
        public async Task A_document_rename_is_offered_only_where_the_document_declares_one_top_level_type()
        {
            const string rules = @"namespace Contoso.Checks

rule TST002 ""One type per file""
    effect
        require file ""{name}.cs""
        when
            type
            not nested

    fix ""Rename file to {expected}""
";
            Assert.Equal(new[] { ("Rename file to Order.cs", "TST002.1.1") }, await OfferedAsync(rules, ("Orders.cs", "public partial class Order { } public partial class Order { }")));
            Assert.Empty(await OfferedAsync(rules, ("Orders.cs", "public class Order { } public class Line { }")));
        }

        [Fact]
        public async Task Fix_all_leaves_out_renames()
        {
            const string rules = @"namespace Contoso.Checks

rule TST003 ""No I on classes""
    effect
        forbid prefix ""I""
        when class

    fix ""Rename to {expected}""

rule TST004 ""No virtual members""
    forbid modifier virtual

    fix ""Remove 'virtual'""
";
            var code = "public class IOrder { public virtual void Save() { } }";
            Assert.Null(await FixAllAsync(rules, code, "TST003.1.1"));
            Assert.NotNull(await FixAllAsync(rules, code, "TST004.1.1"));
        }

        [Fact]
        public async Task A_marker_raises_its_rule_and_is_offered_no_fix()
        {
            const string rules = @"namespace Contoso.Checks

rule TST005 ""Read the clock in UTC""
    forbid System.DateTime.Now

    fix ""Use UtcNow""
        substitute ""$todo(\""Check the time zone\"", global::System.DateTime.UtcNow)""
";
            const string code = "public class Clock { public System.DateTime Read() => System.DateTime.Now; public System.DateTime Day() => /* TODO(TST005): Check the time zone */ System.DateTime.UtcNow; }";
            var (analyzer, _, doc) = Setup(rules, "Clock.cs", code);
            var diagnostics = await DiagnosticsAsync(analyzer, doc);

            Assert.Equal(
                new[] { ("TST005", "Read the clock in UTC"), ("TST005", "Left to finish: Check the time zone") },
                diagnostics.Select(d => (d.Id, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))));
            Assert.Equal(new[] { ("Use UtcNow", "TST005.1.1") }, await OfferedAsync(rules, ("Clock.cs", code)));
        }

        [Fact]
        public async Task A_fix_that_leaves_markers_warns_how_many_and_puts_the_caret_at_the_first()
        {
            const string rules = @"namespace Contoso.Checks

rule TST006 ""Write output through Trace""
    forbid System.Console.WriteLine

    fix ""Use Trace""
        substitute ""global::System.Diagnostics.Trace.TraceInformation($todo(\""Pass the message\"", null), $todo(\""Pass the arguments\"", null))""

rule TST007 ""Read the clock in UTC""
    forbid System.DateTime.Now

    fix ""Use UtcNow""
        substitute ""global::System.DateTime.UtcNow""
";
            const string code = "public class Greeter { public void Greet() => System.Console.WriteLine(\"Hello\"); public System.DateTime Read() => System.DateTime.Now; }";
            var fixedRoots = await AppliedAsync(rules, ("Greeter.cs", code));

            var marked = fixedRoots["TST006.1.1"].GetAnnotatedTokens(WarningAnnotation.Kind).Single();
            Assert.Equal("Leaves 2 TODO markers to finish", WarningAnnotation.GetDescription(marked.GetAnnotations(WarningAnnotation.Kind).Single()));
            Assert.Equal("null", marked.Text);
            Assert.Contains("TODO(TST006): Pass the message", marked.GetPreviousToken().TrailingTrivia.ToString() + marked.LeadingTrivia.ToString());
            Assert.Equal(new[] { marked }, fixedRoots["TST006.1.1"].GetAnnotatedTokens("CodeAction_Navigation"));
            Assert.Empty(fixedRoots["TST007.1.1"].GetAnnotatedTokens(WarningAnnotation.Kind));
        }

        /// <summary>For each code action offered at the rule's diagnostics, by its equivalence key, the document's root once it is applied.</summary>
        private static async Task<Dictionary<string, SyntaxNode>> AppliedAsync(string rules, (string Path, string Code) document)
        {
            var (analyzer, provider, doc) = Setup(rules, document.Path, document.Code);
            var actions = new List<CodeAction>();
            foreach (var diagnostic in await DiagnosticsAsync(analyzer, doc))
            {
                await provider.RegisterCodeFixesAsync(new CodeFixContext(doc, diagnostic, (action, _) => actions.Add(action), CancellationToken.None));
            }

            var roots = new Dictionary<string, SyntaxNode>();
            foreach (var action in actions)
            {
                var operations = await action.GetOperationsAsync(CancellationToken.None);
                var solution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
                roots[action.EquivalenceKey!] = (await solution.GetDocument(doc.Id)!.GetSyntaxRootAsync())!;
            }

            return roots;
        }

        /// <summary>Each code action offered at the rule's diagnostics: its title and equivalence key.</summary>
        private static async Task<List<(string Title, string Key)>> OfferedAsync(string rules, (string Path, string Code) document)
        {
            var (analyzer, provider, doc) = Setup(rules, document.Path, document.Code);
            var offered = new List<(string, string)>();
            foreach (var diagnostic in await DiagnosticsAsync(analyzer, doc))
            {
                await provider.RegisterCodeFixesAsync(new CodeFixContext(doc, diagnostic, (action, _) => offered.Add((action.Title, action.EquivalenceKey ?? "")), CancellationToken.None));
            }

            return offered;
        }

        private static async Task<CodeAction?> FixAllAsync(string rules, string code, string key)
        {
            var (analyzer, provider, doc) = Setup(rules, "Order.cs", code);
            var diagnostics = await DiagnosticsAsync(analyzer, doc);
            var context = new FixAllContext(
                doc,
                provider,
                FixAllScope.Document,
                key,
                provider.FixableDiagnosticIds,
                new Diagnostics(diagnostics),
                CancellationToken.None);
            return await provider.GetFixAllProvider()!.GetFixAsync(context);
        }

        private static (DiagnosticAnalyzer Analyzer, CodeFixProvider Provider, Document Document) Setup(string rules, string path, string code)
        {
            var analyzer = GeneratorTests.BuildAnalyzerFromText("Derived.nosfy", rules);
            var provider = (CodeFixProvider)System.Activator.CreateInstance(analyzer.GetType().GetNestedType(Emitter.FixesClass)!)!;
            var workspace = new AdhocWorkspace();
            var project = workspace.AddProject(ProjectInfo.Create(
                ProjectId.CreateNewId(),
                VersionStamp.Default,
                "Consumer",
                "Consumer",
                LanguageNames.CSharp,
                compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
                metadataReferences: TestReferences.Platform));
            return (analyzer, provider, project.AddDocument(path, code));
        }

        private static async Task<ImmutableArray<Diagnostic>> DiagnosticsAsync(DiagnosticAnalyzer analyzer, Document document)
        {
            var compilation = (await document.Project.GetCompilationAsync())!;
            var diagnostics = await compilation.WithAnalyzers(ImmutableArray.Create(analyzer)).GetAnalyzerDiagnosticsAsync();
            return diagnostics.OrderBy(d => d.Location.SourceSpan.Start).ToImmutableArray();
        }

        private sealed class Diagnostics : FixAllContext.DiagnosticProvider
        {
            private readonly ImmutableArray<Diagnostic> _diagnostics;

            public Diagnostics(ImmutableArray<Diagnostic> diagnostics) => _diagnostics = diagnostics;

            public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken) => Task.FromResult<IEnumerable<Diagnostic>>(_diagnostics);

            public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken) => Task.FromResult<IEnumerable<Diagnostic>>(_diagnostics);

            public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken) => Task.FromResult<IEnumerable<Diagnostic>>(Enumerable.Empty<Diagnostic>());
        }
    }
}
