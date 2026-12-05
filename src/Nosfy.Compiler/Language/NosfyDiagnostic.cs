using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Nosfy.Compiler.Language
{
    /// <summary>
    /// A problem in a .nosfy file, located by span in that file.
    /// </summary>
    public sealed record NosfyDiagnostic(DiagnosticDescriptor Descriptor, TextSpan Span, params object[] Arguments)
    {
        public string Message => string.Format(Descriptor.MessageFormat.ToString(), Arguments);

        public bool IsError => Descriptor.DefaultSeverity == DiagnosticSeverity.Error;
    }

    public static class NosfyDiagnostics
    {
        private const string Category = "Nosfy.Compiler";

        public static readonly DiagnosticDescriptor SyntaxError = new DiagnosticDescriptor(
            "NOSFY001", "Syntax error in rules file", "{0}", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor NotSupported = new DiagnosticDescriptor(
            "NOSFY002", "Rules feature not supported yet",
            "{0} is not supported by this version of the rules compiler", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor SemanticError = new DiagnosticDescriptor(
            "NOSFY003", "Invalid rule definition", "{0}", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor GeneratorCrash = new DiagnosticDescriptor(
            "NOSFY004", "Rules compiler failed", "The rules compiler failed on '{0}': {1}", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor UnconstrainedCustom = new DiagnosticDescriptor(
            "NOSFY005", "Custom condition runs on every reference", "{0}", Category, DiagnosticSeverity.Warning, true);
    }
}
