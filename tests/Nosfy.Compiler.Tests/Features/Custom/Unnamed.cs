using System.Linq;
using Microsoft.CodeAnalysis;

namespace Contoso.Custom
{
    partial class Unnamed
    {
        private static bool IsObsolete(ISymbol symbol) =>
            symbol.GetAttributes().Any(a => a.AttributeClass?.Name == "ObsoleteAttribute");

        // Throws on anything but a type: the rule's pattern has to run first.
        private static bool IsLedger(ISymbol symbol) => ((INamedTypeSymbol)symbol).Name == "Ledger";
    }
}
