using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Rules.Engine;

namespace Contoso.Custom
{
    // The rules project's half of the generated analyzer: `custom Name` calls these methods.
    partial class CustomRuleSetAnalyzer
    {
        private static bool HasManyParameters(ISymbol symbol) =>
            symbol is IMethodSymbol { Parameters.Length: > 3 };

        // Runs once per compilation: the lookup isn't repeated for each symbol.
        private static Func<ISymbol, bool> IsTaskType(Compilation compilation)
        {
            var task = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
            return symbol => symbol is INamedTypeSymbol type && Derives(type, task);
        }

        private static bool ResultDiscarded(Reference reference) =>
            reference.Operation is IInvocationOperation { Parent: IExpressionStatementOperation };

        private static Func<Reference, bool> BlocksInAsync(Compilation compilation)
        {
            var task = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
            return reference =>
                reference.Symbol is IPropertySymbol { Name: "Result" } property
                && Derives(property.ContainingType, task)
                && reference.SemanticModel.GetEnclosingSymbol(reference.Syntax.SpanStart, reference.CancellationToken) is IMethodSymbol { IsAsync: true };
        }

        private static bool Derives(ITypeSymbol? type, INamedTypeSymbol? target)
        {
            for (var current = type; current != null && target != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, target))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
