using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Binding;
using Nosfy.ExampleRunner;
using static VerifyXunit.Verifier;

namespace Nosfy.Compiler.Tests
{
    /// <summary>The stubs the example runner writes for names an `assembly` provides, as source.</summary>
    public class ProvidedStubsTests
    {
        private static readonly ImmutableArray<BoundAssembly> Assemblies = ImmutableArray.Create(
            new BoundAssembly("Contoso.Orders", ImmutableArray.Create(new BoundProvides("Contoso.Orders", Below: true, default))),
            new BoundAssembly("Contoso.Billing", ImmutableArray.Create(new BoundProvides("Contoso.Billing", Below: true, default))));

        private static readonly ImmutableArray<BoundProvidedName> Hints = ImmutableArray.Create(
            new BoundProvidedName("Contoso.Orders", "Contoso.Orders.Order.Total", BoundNameKind.Symbol, default),
            new BoundProvidedName("Contoso.Orders", "Contoso.Orders.Repo.Delete", BoundNameKind.Symbol, default));

        private const string Example = """
            using System;
            using System.Threading.Tasks;
            using Contoso.Orders;
            using Bill = Contoso.Billing;

            [Prints("receipts", Copies = 2)]
            class Report : Handler, IAudited
            {
                public override int Run(string name) => Save(name);

                async Task<decimal> Sum(Repo repo, Guid id)
                {
                    var order = repo.Load(id);
                    if (order.IsOpen && !Repo.Shared.Exists(id))
                    {
                        await repo.FlushAsync();
                        repo.Delete(new Customer(1, "Ada") { IsVip = true });
                    }

                    Bill.Invoice invoice = Bill.Invoices.For(order);
                    Console.WriteLine(repo.Find(x => true).Total);
                    return order.Total;
                }
            }
            """;

        [Theory]
        [InlineData("net8.0")]
        [InlineData("netstandard2.0")]
        public Task Stubs_for_an_example(string target)
        {
            var setup = ExampleSetup.Create(target, ImmutableArray<BoundPrelude>.Empty);
            var tree = ExampleSetup.Parse(Example, "Example.cs");
            var compilation = setup.Compilation.AddSyntaxTrees(tree);

            var references = ProvidedStubs.For(compilation, tree, Assemblies, ImmutableArray<string>.Empty, Hints, out var sources);

            var errors = setup.Compilation.AddReferences(references).AddSyntaxTrees(tree).GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.ToString());
            var text = string.Join("\n", sources.Select(s => $"// {s.Assembly}\n{s.Source}"))
                + "\n// Errors left in the example:\n" + string.Join("\n", errors.DefaultIfEmpty("(none)")) + "\n";
            return Verify(text).UseParameters(target);
        }
    }
}
