namespace Contoso.Features
{
    public partial class Symbols
    {
        private static bool InCall(Nosfy.Engine.Reference reference) =>
            reference.Syntax.ToString().StartsWith("nameof(", System.StringComparison.Ordinal)
            && reference.Operation?.Parent is Microsoft.CodeAnalysis.Operations.IArgumentOperation;
    }
}
