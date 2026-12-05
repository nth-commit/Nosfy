using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace Contoso.Fix
{
    partial class CustomInvalid
    {
        private static bool IsConsole(ISymbol symbol) => symbol.Name == "Console";

        private static Task<Document> Rewrite(Document document, Diagnostic diagnostic, CancellationToken cancellationToken) =>
            Task.FromResult(document);
    }
}
