using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using Kind = Nosfy.Compiler.Language.NosfyGrammar.Kind;
using Node = Nosfy.Compiler.Language.NosfyGrammar.Node;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Type variables, as in <c>IHandler&lt;$T&gt;</c>: where a file writes them, and where they
    /// may stand. A `require implements X` or `require derives X` binds them in its top-level
    /// `implements` and `derives` conditions, and X uses them. They stand nowhere else yet.
    /// </summary>
    internal static class TypeVariables
    {
        /// <summary>A type variable as written.</summary>
        /// <param name="Name">With its '$', as in "$T".</param>
        /// <param name="Nested">Whether it is inside another type argument, as in <c>IHandler&lt;List&lt;$T&gt;&gt;</c>.</param>
        /// <param name="ReportedElsewhere">
        /// Whether binding its reference reports a type argument there already: on
        /// an attribute, before a name's last part, or in a pattern with wildcards.
        /// </param>
        public sealed record Use(string Name, TextSpan Span, bool Nested, bool ReportedElsewhere);

        /// <summary>The type variables under <paramref name="node"/>, in the order written.</summary>
        public static List<Use> In(Node? node)
        {
            var uses = new List<Use>();
            if (node != null)
            {
                Collect(node, nested: false, elsewhere: false, uses);
            }

            return uses;
        }

        /// <summary>The type variables under each of <paramref name="nodes"/>, in order.</summary>
        public static List<Use> In(IEnumerable<Node?> nodes) => nodes.SelectMany(In).ToList();

        private static void Collect(Node node, bool nested, bool elsewhere, List<Use> uses)
        {
            switch (node.Kind)
            {
                case Kind.TypeArgument:
                    var argument = new NosfyGrammar.TypeArgumentSyntax(node);
                    if (argument.Choice?.Value is NosfyGrammar.VariableTypeArgumentSyntax { Name: { } name })
                    {
                        uses.Add(new Use(name, node.Span, nested, elsewhere));
                        return;
                    }

                    // A type argument's own type arguments are nested.
                    CollectChildren(node, nested: true, elsewhere, uses);
                    return;
                case Kind.Part when new NosfyGrammar.PartSyntax(node).Choice?.Value is NosfyGrammar.AttributePartPartSyntax:
                case Kind.HeaderPart when new NosfyGrammar.HeaderPartSyntax(node).Choice?.Value is NosfyGrammar.AttributeHeaderPartHeaderPartSyntax:
                case Kind.FixAction when new NosfyGrammar.FixActionSyntax(node).Choice?.Value is NosfyGrammar.RemoveAttributeFixActionFixActionSyntax:
                case Kind.Pattern when new NosfyGrammar.PatternSyntax(node).HasWildcards:
                    CollectChildren(node, nested, elsewhere: true, uses);
                    return;
                case Kind.TypeRef or Kind.Pattern:
                    // Only a name's last part may have type arguments other than '_'.
                    var parts = node.Children.OfType<Node>().ToList();
                    for (var i = 0; i < parts.Count; i++)
                    {
                        Collect(parts[i], nested, elsewhere || i < parts.Count - 1, uses);
                    }

                    return;
                default:
                    CollectChildren(node, nested, elsewhere, uses);
                    return;
            }
        }

        private static void CollectChildren(Node node, bool nested, bool elsewhere, List<Use> uses)
        {
            foreach (var child in node.Children.OfType<Node>())
            {
                Collect(child, nested, elsewhere, uses);
            }
        }

        /// <summary>
        /// An error for each type variable in <paramref name="uses"/>, which stand where none can
        /// yet: <paramref name="where"/> names the place, as in "A type variable in a selector".
        /// </summary>
        public static IEnumerable<Problem> NotHere(IEnumerable<Use> uses, string where) =>
            uses.Where(use => !use.ReportedElsewhere).Select(use => NotSupported(use.Span, where));

        /// <summary>A type variable inside another type argument, which can't bind yet.</summary>
        public static Problem? Nested(Use use) =>
            use.Nested ? NotSupported(use.Span, "A type variable inside another type argument, as in 'IHandler<List<$T>>',") : null;
    }
}
