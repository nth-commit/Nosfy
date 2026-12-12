using System.Linq;
using System.Threading.Tasks;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// `in file "G"` and `to file "G"` test the document an occurrence is written in. A namespace
    /// or partial type declared in several documents doesn't bring its other documents along.
    /// Examples compile one document of their own, so these tests build compilations of several.
    /// </summary>
    public class FileScopeTests
    {
        private const string Rules = @"namespace Contoso.Checks

rule TST001 ""Console only in tests""
    forbid reference System.Console
        not inside any
            where file=""*Tests.cs""
";

        [Fact]
        public async Task A_namespace_declared_in_a_matching_document_does_not_cover_the_others()
        {
            var analyzer = GeneratorTests.BuildAnalyzerFromText("FileScope.nosfy", Rules);
            var diagnostics = await GeneratorTests.Analyze(
                analyzer,
                ("OrderTests.cs", "namespace Contoso { public class OrderTests { public void Run() => System.Console.WriteLine(); } }"),
                ("Order.cs", "namespace Contoso { public class Order { public void Print() => System.Console.WriteLine(); } }"));

            Assert.Equal(new[] { "Order.cs" }, diagnostics.Select(d => d.Location.SourceTree!.FilePath));
        }

        [Fact]
        public async Task A_partial_type_with_a_part_in_a_matching_document_does_not_cover_its_other_parts()
        {
            var analyzer = GeneratorTests.BuildAnalyzerFromText("FileScope.nosfy", Rules);
            var diagnostics = await GeneratorTests.Analyze(
                analyzer,
                ("LedgerTests.cs", "public partial class Ledger { public void Check() => System.Console.WriteLine(); }"),
                ("Ledger.cs", "public partial class Ledger { public void Print() => System.Console.WriteLine(); }"));

            Assert.Equal(new[] { "Ledger.cs" }, diagnostics.Select(d => d.Location.SourceTree!.FilePath));
        }

        [Fact]
        public async Task A_selector_under_not_inside_tests_the_occurrences_document_too()
        {
            const string rules = @"namespace Contoso.Checks

selector TestCode = file=""*Tests.cs""

rule TST002 ""Console only in tests""
    forbid reference System.Console
        not inside any
            where is=TestCode
";
            var analyzer = GeneratorTests.BuildAnalyzerFromText("FileScope.nosfy", rules);
            var diagnostics = await GeneratorTests.Analyze(
                analyzer,
                ("OrderTests.cs", "namespace Contoso { public class OrderTests { public void Run() => System.Console.WriteLine(); } }"),
                ("Order.cs", "namespace Contoso { public class Order { public void Print() => System.Console.WriteLine(); } }"));

            Assert.Equal(new[] { "Order.cs" }, diagnostics.Select(d => d.Location.SourceTree!.FilePath));
        }
    }
}
