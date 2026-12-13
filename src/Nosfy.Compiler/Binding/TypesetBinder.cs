using System.Collections.Generic;
using System.Linq;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds a file's typesets. A typeset is a named type test: its value, after '=', is a type
    /// test, and it holds for a type the test holds for. Each binds on its own, as a selector does
    /// (see <see cref="SelectorBinder"/>), which also finds them by name.
    /// </summary>
    internal sealed class TypesetBinder : SectionBinder
    {
        public TypesetBinder(BindSession session)
            : base(session)
        {
        }

        // Typeset ::= 'typeset' Identifier '=' SymbolTest TypesetBlock?
        /// <summary>
        /// A typeset's test: its value, a type test that holds no selector and no kind of member.
        /// Only examples go under it. A value of a type variable alone, as in 'typeset Entity = $T',
        /// is the scan form, which this compiler doesn't build yet.
        /// </summary>
        public Bound<BoundPredicate> Bind(NosfyGrammar.TypesetSyntax typeset)
        {
            if (typeset.SymbolTest is not { } value || value.Node.ErrorAtEnd() != null || Failed(typeset.Node))
            {
                return Bound<BoundPredicate>.Failed;
            }

            var alternatives = value.SymbolAlts;
            if (alternatives.Any(alt => alt.Choice?.Value is NosfyGrammar.VariableSymbolSymbolAltSyntax))
            {
                return alternatives.Count == 1
                    ? Fail<BoundPredicate>(NotSupported(value.Node.Span, "A typeset that scans, as in 'typeset Entity = $T' with 'on' lines under it,", "list the types, as in 'typeset Entity = Contoso.Order|Contoso.Line'"))
                    : Fail<BoundPredicate>(Error(value.Node.Span, "A scan's value is '$T' alone; combine sets in another typeset, as 'typeset Stored = Entity|OwnedType'"));
            }

            var problems = CheckLines(typeset);
            if (ConditionBinder.CheckSpacing(value.Node) is { } spaced)
            {
                problems.Add(spaced);
            }

            if (problems.Count > 0)
            {
                return Fail<BoundPredicate>(problems);
            }

            return Conditions.BindSymbolTest(value, ValuePlace.Typeset)
                .Unless(TypeVariables.NotHere(TypeVariables.In(value.Node), "A type variable in a typeset").ToList());
        }

        /// <summary>The lines under a typeset of the list form, which are its examples.</summary>
        private static List<Problem> CheckLines(NosfyGrammar.TypesetSyntax typeset)
        {
            var problems = new List<Problem>();
            foreach (var line in typeset.TypesetBlock?.Lines ?? System.Array.Empty<NosfyGrammar.TypesetBlockLine>())
            {
                if (line.Value is not NosfyGrammar.TypesetItemSyntax { Choice: NosfyGrammar.ClauseSyntax clause })
                {
                    continue;
                }

                var word = FirstToken(clause.Node);
                var on = clause.Choice?.Value is NosfyGrammar.PlaceClauseClauseSyntax { ClauseWord: NosfyGrammar.ClauseWord.On };
                problems.Add(Error(word.Span, on
                    ? "'on' lines belong to a scan, whose value is '$T' alone"
                    : "A typeset's types are on its line, after '=', and only its examples go under it"));
            }

            return problems;
        }
    }
}
