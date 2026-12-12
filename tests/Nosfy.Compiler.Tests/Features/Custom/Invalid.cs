using System;
using Microsoft.CodeAnalysis;
using Nosfy.Engine;

namespace Contoso.Custom
{
    partial class Invalid
    {
        private static int Counts(ISymbol symbol) => 0;

        private bool Instance(ISymbol symbol) => true;

        private static bool Overloaded(ISymbol symbol) => true;

        private static Func<ISymbol, bool> Overloaded(Compilation compilation) => _ => true;

        private static bool InAsync(Reference reference) => true;

        private static bool IsDomain(ISymbol symbol) => true;

        private static bool Either(ISymbol symbol) => true;

        private static bool Either(Reference reference) => true;
    }
}
