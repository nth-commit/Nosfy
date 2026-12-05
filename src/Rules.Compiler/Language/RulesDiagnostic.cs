using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Rules.Compiler.Language
{
    /// <summary>
    /// A problem in a .rules file, located by span in that file.
    /// </summary>
    public sealed record RulesDiagnostic(DiagnosticDescriptor Descriptor, TextSpan Span, params object[] Arguments)
    {
        public string Message => string.Format(Descriptor.MessageFormat.ToString(), Arguments);

        public bool IsError => Descriptor.DefaultSeverity == DiagnosticSeverity.Error;
    }

    public static class RulesDiagnostics
    {
        private const string Category = "Rules.Compiler";

        public static readonly DiagnosticDescriptor SyntaxError = new DiagnosticDescriptor(
            "RULES001", "Syntax error in rules file", "{0}", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor NotSupported = new DiagnosticDescriptor(
            "RULES002", "Rules feature not supported yet",
            "{0} is not supported by this version of the rules compiler", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor SemanticError = new DiagnosticDescriptor(
            "RULES003", "Invalid rule definition", "{0}", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor GeneratorCrash = new DiagnosticDescriptor(
            "RULES004", "Rules compiler failed", "The rules compiler failed on '{0}': {1}", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor UnconstrainedCustom = new DiagnosticDescriptor(
            "RULES005", "Custom condition runs on every reference", "{0}", Category, DiagnosticSeverity.Warning, true);
    }
}
