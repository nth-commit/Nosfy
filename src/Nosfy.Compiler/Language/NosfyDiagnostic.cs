using System.Collections.Concurrent;
using System.Linq;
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
            "{0}", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor SemanticError = new DiagnosticDescriptor(
            "NOSFY003", "Invalid rule definition", "{0}", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor GeneratorCrash = new DiagnosticDescriptor(
            "NOSFY004", "Rules compiler failed", "The rules compiler failed on '{0}': {1}", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor UnconstrainedCustom = new DiagnosticDescriptor(
            "NOSFY005", "Custom condition runs on every reference", "{0}", Category, DiagnosticSeverity.Warning, true);

        /// <summary>
        /// A selector whose only filter is an `is=` of types, which a typeset names. NOSFY006 isn't
        /// used: the decision register names it for a warning L44 turned down.
        /// </summary>
        public static readonly DiagnosticDescriptor SelectorOfTypes = new DiagnosticDescriptor(
            "NOSFY007", "Selector that only lists types", "{0}", Category, DiagnosticSeverity.Warning, true);

        private static readonly DiagnosticDescriptor[] Reported = { SyntaxError, NotSupported, SemanticError, UnconstrainedCustom, SelectorOfTypes };

        /// <summary>One descriptor for each C# error ID a template has given, so the C# code shows in the rules file.</summary>
        private static readonly ConcurrentDictionary<string, DiagnosticDescriptor> CSharpErrors = new ConcurrentDictionary<string, DiagnosticDescriptor>();

        /// <summary>
        /// A problem from <c>NosfyCompiler.Compile</c> as a diagnostic. Its code is a NOSFY ID or,
        /// for an error in a template's C#, the C# ID. A parser error has none: it is NOSFY001.
        /// </summary>
        internal static NosfyDiagnostic From(Problem problem)
        {
            var descriptor = problem.Code == null ? (problem.Stage == Stage.Semantic ? SemanticError : SyntaxError)
                : Reported.FirstOrDefault(d => d.Id == problem.Code)
                    ?? CSharpErrors.GetOrAdd(problem.Code, id => new DiagnosticDescriptor(id, "C# error in a fix template", "{0}", Category, DiagnosticSeverity.Error, true));
            return new NosfyDiagnostic(descriptor, problem.Span, problem.Message);
        }
    }
}
