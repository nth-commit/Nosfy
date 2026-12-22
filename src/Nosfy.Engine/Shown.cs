using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
{
    /// <summary>How a message writes a symbol.</summary>
    internal static class Shown
    {
        private static readonly Regex DottedName = new Regex(@"(?<![\w.$])[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)+", RegexOptions.CultureInvariant);

        /// <summary>
        /// A symbol in the compiler's short form: a type or member with its containing types and no namespace,
        /// as in <c>Orders.Total(Store)</c>. A namespace is written in full, and an assembly by its name.
        /// </summary>
        public static string Name(ISymbol symbol) => symbol switch
        {
            INamespaceSymbol => symbol.ToDisplayString(),
            IAssemblySymbol assembly => assembly.Name,
            _ => symbol.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
        };

        /// <summary>
        /// Text from a rule, as {expected} prints it, with each dotted name's namespace dropped:
        /// <c>Contoso.Requests.IHandler&lt;Contoso.Requests.Command&gt;</c> is <c>IHandler&lt;Command&gt;</c>.
        /// A name that is a namespace as a whole stays in full.
        /// </summary>
        public static string Written(string text, Compilation compilation) => DottedName.Replace(text, match =>
        {
            var parts = match.Value.Split('.');
            var space = compilation.GlobalNamespace;
            var i = 0;
            while (i < parts.Length && space.GetNamespaceMembers().FirstOrDefault(n => n.Name == parts[i]) is { } next)
            {
                space = next;
                i++;
            }

            return i == 0 || i == parts.Length ? match.Value : string.Join(".", parts.Skip(i));
        });
    }
}
