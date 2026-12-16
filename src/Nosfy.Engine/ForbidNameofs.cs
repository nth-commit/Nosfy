using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Nosfy.Engine
{
    public abstract partial class RuleSetAnalyzer
    {
        /// <summary>
        /// `forbid nameof C` reports the whole `nameof(...)` when the symbol it names matches. Its
        /// rules are tested as those of `forbid reference` are, at the `nameof`.
        /// </summary>
        private static void AnalyzeNameof(SyntaxNodeAnalysisContext context, UseRule[] rules)
        {
            var invocation = (InvocationExpressionSyntax)context.Node;

            // A method may be called nameof too: then this is a call of it.
            if (!IsNameof(invocation) || context.SemanticModel.GetOperation(invocation, context.CancellationToken) is not INameOfOperation)
            {
                return;
            }

            var named = context.SemanticModel.GetSymbolInfo(invocation.ArgumentList.Arguments[0].Expression, context.CancellationToken);
            var candidates = named.Symbol is { } symbol ? new[] { symbol } : (IReadOnlyList<ISymbol>)named.CandidateSymbols;
            Report(context.ReportDiagnostic, context.SemanticModel, invocation, invocation.GetLocation(), candidates, rules, context.CancellationToken);
        }

        /// <summary>Whether a call is written as a `nameof`.</summary>
        internal static bool IsNameof(SyntaxNode node) =>
            node is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "nameof" }, ArgumentList.Arguments.Count: 1 };
    }
}
