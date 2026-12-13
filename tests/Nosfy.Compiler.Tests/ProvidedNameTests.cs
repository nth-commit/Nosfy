using System.Linq;
using System.Threading.Tasks;

namespace Nosfy.Compiler.Tests
{
    /// <summary>
    /// The analyzer checks the names an `assembly` item provides when it runs on that assembly.
    /// Examples compile as an assembly of their own, so these tests name the compilation.
    /// </summary>
    public class ProvidedNameTests
    {
        private const string Rules = @"namespace Contoso.Checks

assembly ""Contoso.Orders""
    provides Contoso.Orders.**

assembly ""Contoso.Orders.Api""
    provides Contoso.Orders.Api.**
    provides Contoso.Startup

selector Cached
    is=Contoso.Orders.Cache<_>

rule ASM001 ""Bans""
    forbid reference any
        inside Contoso.Orders.Api.Controller
        where is=Contoso.Orders.Order.Total|Cached

rule ASM002 ""Attributes""
    forbid attribute=Contoso.Orders.Audit
";

        private const string Orders = @"namespace Contoso.Orders
{
    public class Order { public int Total { get; set; } }
    public class Cache<T> { }
    public class AuditAttribute : System.Attribute { }
}";

        private static async Task<string[]> Check(string assembly, string code, string rules = Rules)
        {
            var analyzer = GeneratorTests.BuildAnalyzerFromText("Checks.nosfy", rules);
            var diagnostics = await GeneratorTests.AnalyzeAssembly(analyzer, assembly, ("Code.cs", code));
            return diagnostics.Select(d => $"{d.Id}: {d.GetMessage()}").ToArray();
        }

        [Theory]
        [InlineData("Contoso.Orders")]
        [InlineData("contoso.orders")]
        public async Task An_assembly_that_declares_its_names_reports_nothing(string assembly) =>
            Assert.Empty(await Check(assembly, Orders));

        [Fact]
        public async Task A_name_its_assembly_does_not_declare_is_reported_once_at_its_place_in_the_rules() =>
            Assert.Equal(
                new[]
                {
                    "NOSFY020: 'Contoso.Orders.Audit' in Checks.nosfy(19,22) isn't declared in Contoso.Orders",
                    "NOSFY020: 'Contoso.Orders.Cache<_>' in Checks.nosfy(11,8) isn't declared in Contoso.Orders",
                    "NOSFY020: 'Contoso.Orders.Order.Total' in Checks.nosfy(16,18) isn't declared in Contoso.Orders",
                },
                (await Check("Contoso.Orders", "namespace Contoso.Orders { public class Order { } public class Cache { } public class Audit { } }")).OrderBy(d => d, System.StringComparer.Ordinal));

        [Fact]
        public async Task The_longest_name_decides_the_assembly_and_an_exact_provides_line_is_checked() =>
            Assert.Equal(
                new[]
                {
                    "NOSFY020: 'Contoso.Orders.Api.**' in Checks.nosfy(7,14) matches nothing declared in Contoso.Orders.Api",
                    "NOSFY020: 'Contoso.Orders.Api.Controller' in Checks.nosfy(15,16) isn't declared in Contoso.Orders.Api",
                    "NOSFY020: 'Contoso.Startup' in Checks.nosfy(8,14) isn't declared in Contoso.Orders.Api",
                },
                (await Check("Contoso.Orders.Api", "class Other { }")).OrderBy(d => d, System.StringComparer.Ordinal));

        [Fact]
        public async Task A_name_and_a_provides_line_under_an_alias_are_checked_by_their_full_names() =>
            Assert.Equal(
                new[] { "NOSFY020: 'Contoso.Orders.Missing' in Checks.nosfy(9,22) isn't declared in Contoso.Orders" },
                await Check("Contoso.Orders", Orders, @"namespace Contoso.Checks

alias Orders = Contoso.Orders

assembly ""Contoso.Orders""
    provides Orders.**

rule ASM001 ""Bans""
    forbid reference Orders.Missing|Orders.Order
"));

        private const string Globs = @"namespace Contoso.Checks

alias Orders = Contoso.Orders

assembly ""Contoso.Orders""
    provides Orders.**

rule ASM001 ""Globs""
    forbid reference Orders.Legacy.**|Orders.*.Total|Contoso.**.Infrastructure|**.Nothing
        not inside Orders.**
";

        [Fact]
        public async Task A_glob_that_matches_something_its_assembly_declares_is_not_reported() =>
            Assert.Empty(await Check("Contoso.Orders", "namespace Contoso.Orders { class Order { int Total; } } namespace Contoso.Orders.Legacy { class Old { } }", Globs));

        [Fact]
        public async Task A_glob_that_matches_nothing_its_assembly_declares_is_reported() =>
            Assert.Equal(
                new[]
                {
                    "NOSFY020: 'Contoso.Orders.*.Total' in Checks.nosfy(9,39) matches nothing declared in Contoso.Orders",
                    "NOSFY020: 'Contoso.Orders.Legacy.**' in Checks.nosfy(9,22) matches nothing declared in Contoso.Orders",
                },
                (await Check("Contoso.Orders", "namespace Contoso.Orders { class Order { class Line { int Total; } } } namespace Contoso.Legacy { class Old { } }", Globs)).OrderBy(d => d, System.StringComparer.Ordinal));

        [Fact]
        public async Task A_provides_line_for_everything_under_a_name_must_match_something() =>
            Assert.Equal(
                new[] { "NOSFY020: 'Contoso.Ordres.**' in Checks.nosfy(4,14) matches nothing declared in Contoso.Orders" },
                await Check("Contoso.Orders", Orders, @"namespace Contoso.Checks

assembly ""Contoso.Orders""
    provides Contoso.Ordres.**

rule ASM001 ""A""
    forbid reference System.Console
"));

        [Fact]
        public async Task A_glob_that_another_assembly_may_match_is_not_checked() =>
            Assert.Empty(await Check("Contoso.Orders", Orders, @"namespace Contoso.Checks

assembly ""Contoso.Orders""
    provides Contoso.Orders.**

assembly ""Contoso.Orders.Api""
    provides Contoso.Orders.Api.**

rule ASM001 ""A""
    forbid reference Contoso.Orders.**.Startup
"));

        [Fact]
        public async Task Another_assembly_checks_nothing() =>
            Assert.Empty(await Check("Contoso.Billing", "class Other { }"));

        [Fact]
        public async Task A_name_from_a_reference_is_not_declared_in_the_assembly() =>
            Assert.Equal(
                new[]
                {
                    "NOSFY020: 'System.Console' in Checks.nosfy(7,22) isn't declared in Contoso.Text",
                },
                await Check("Contoso.Text", "namespace System.Text { class Local { } }", @"namespace Contoso.Checks

assembly ""Contoso.Text""
    provides System.**

rule ASM001 ""A""
    forbid reference System.Console
        inside System.Text
"));

        private const string EveryArity = @"namespace Contoso.Checks

assembly ""Contoso.Handlers""
    provides Contoso.IHandler<..>
    provides Contoso.Outer<..>.**

assembly ""Contoso.Pairs""
    provides Contoso.IHandler<_, _>

rule ASM001 ""A""
    forbid reference Contoso.IHandler<_>|Contoso.IHandler<_, _>|Contoso.Outer<_>.Inner
";

        [Fact]
        public async Task A_provides_line_for_every_arity_covers_each_arity_its_assembly_declares() =>
            Assert.Empty(await Check("Contoso.Handlers", "namespace Contoso { interface IHandler<T> { } class Outer<T> { class Inner { } } }", EveryArity));

        [Fact]
        public async Task A_provides_line_for_every_arity_must_match_something_and_each_name_under_it_is_checked() =>
            Assert.Equal(
                new[]
                {
                    "NOSFY020: 'Contoso.IHandler<..>' in Checks.nosfy(4,14) isn't declared in Contoso.Handlers",
                    "NOSFY020: 'Contoso.IHandler<_>' in Checks.nosfy(11,22) isn't declared in Contoso.Handlers",
                    "NOSFY020: 'Contoso.Outer<..>.**' in Checks.nosfy(5,14) matches nothing declared in Contoso.Handlers",
                    "NOSFY020: 'Contoso.Outer<_>.Inner' in Checks.nosfy(11,65) isn't declared in Contoso.Handlers",
                },
                (await Check("Contoso.Handlers", "namespace Contoso { class Other { } }", EveryArity)).OrderBy(d => d, System.StringComparer.Ordinal));

        [Fact]
        public async Task An_exact_arity_wins_over_every_arity() =>
            Assert.Equal(
                new[] { "NOSFY020: 'Contoso.IHandler<_, _>' in Checks.nosfy(8,14) isn't declared in Contoso.Pairs" },
                await Check("Contoso.Pairs", "namespace Contoso { class Other { } }", EveryArity));

        private const string Overloads = @"namespace Contoso.Checks

assembly ""Contoso.Orders""
    provides Contoso.Orders.**

rule ASM001 ""Lists""
    forbid reference Contoso.Orders.Repo.Get(System.Guid)|Contoso.Orders.Repo.Get(.., string)|Contoso.Orders.Repo.Find(System.Guid)|Contoso.Orders.Repo.Missing(int)

rule ASM002 ""Lists that match""
    forbid reference Contoso.Orders.Repo.Get(int)|Contoso.Orders.Repo.Get(.., int, ..)|Contoso.Orders.Repo.Find(System.Collections.Generic.List<string>)|Contoso.Orders.Repo.Make(System.Guid)

rule ASM003 ""A list on a 'where' line""
    forbid reference method
        where is=Contoso.Orders.Repo.Get parameters=(.., System.Guid, ..)
";

        private const string Repo = @"namespace Contoso.Orders
{
    using System.Collections.Generic;
    public class Repo
    {
        public int Get(int id) => id;
        public int Get(int id, int version) => id;
        public T Find<T>(List<T> items) => items[0];
        public T Make<T>(T seed) => seed;
    }
}";

        [Fact]
        public async Task A_parameter_list_that_no_declared_overload_matches_is_reported_and_a_missing_name_once() =>
            Assert.Equal(
                new[]
                {
                    "NOSFY020: 'Contoso.Orders.Repo.Find(System.Guid)' in Checks.nosfy(7,95) matches no overload declared in Contoso.Orders",
                    "NOSFY020: 'Contoso.Orders.Repo.Get(.., System.Guid, ..)' in Checks.nosfy(14,18) matches no overload declared in Contoso.Orders",
                    "NOSFY020: 'Contoso.Orders.Repo.Get(.., string)' in Checks.nosfy(7,59) matches no overload declared in Contoso.Orders",
                    "NOSFY020: 'Contoso.Orders.Repo.Get(System.Guid)' in Checks.nosfy(7,22) matches no overload declared in Contoso.Orders",
                    "NOSFY020: 'Contoso.Orders.Repo.Missing' in Checks.nosfy(7,133) isn't declared in Contoso.Orders",
                },
                (await Check("Contoso.Orders", Repo, Overloads)).OrderBy(d => d, System.StringComparer.Ordinal));
    }
}
