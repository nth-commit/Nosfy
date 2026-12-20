using System.Linq;
using Microsoft.CodeAnalysis.CSharp;

namespace Contoso.Features
{
    public partial class Custom
    {
        // A GFM delimiter row: only pipes, dashes, colons and spaces, with a dash.
        private static bool DelimiterRow(Nosfy.Engine.StringContent content) =>
            content.Line.Contains('-') && content.Line.All(c => c is '|' or '-' or ':' or ' ');

        // A line whose holes are all strings.
        private static System.Func<Nosfy.Engine.StringContent, bool> StringHoles(Microsoft.CodeAnalysis.Compilation compilation)
        {
            var text = compilation.GetSpecialType(Microsoft.CodeAnalysis.SpecialType.System_String);
            return content => content.Holes.Length > 0 && content.Holes.All(hole =>
                Microsoft.CodeAnalysis.SymbolEqualityComparer.Default.Equals(content.SemanticModel.GetTypeInfo(hole.Expression, content.CancellationToken).Type, text));
        }

        private static bool Long(Nosfy.Engine.StringContent content) => content.Line.Length > 20;

        private static bool Symbol(Microsoft.CodeAnalysis.ISymbol symbol) => true;
    }
}
