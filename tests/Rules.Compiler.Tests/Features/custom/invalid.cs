using System;
using Microsoft.CodeAnalysis;
using Rules.Engine;

namespace Contoso.Custom
{
    partial class CustomRuleSetAnalyzer
    {
        private static int Counts(ISymbol symbol) => 0;

        private bool Instance(ISymbol symbol) => true;

        private static bool Overloaded(ISymbol symbol) => true;

        private static Func<ISymbol, bool> Overloaded(Compilation compilation) => _ => true;

        private static bool InAsync(Reference reference) => true;

        private static bool IsDomain(ISymbol symbol) => true;
    }
}
