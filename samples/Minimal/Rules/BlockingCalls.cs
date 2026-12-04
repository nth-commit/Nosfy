using System;
using Microsoft.CodeAnalysis;
using Rules.Engine;

namespace Contoso.Minimal
{
    // The rules project's half of the generated analyzer: `custom BlocksInAsync` in minimal.rules
    // calls this method.
    partial class MinimalRuleSetAnalyzer
    {
        /// <summary>
        /// Task.Result or Task.Wait() in an async method or lambda. Runs once per compilation, so
        /// Task is looked up once; the returned test runs for each reference.
        /// </summary>
        private static Func<Reference, bool> BlocksInAsync(Compilation compilation)
        {
            var task = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
            return reference =>
                reference.Symbol is IPropertySymbol { Name: "Result" } or IMethodSymbol { Name: "Wait" }
                && IsTask(reference.Symbol.ContainingType, task)
                && reference.SemanticModel.GetEnclosingSymbol(reference.Syntax.SpanStart, reference.CancellationToken) is IMethodSymbol { IsAsync: true };
        }

        private static bool IsTask(ITypeSymbol? type, INamedTypeSymbol? task)
        {
            for (var current = type; current != null && task != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, task))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
