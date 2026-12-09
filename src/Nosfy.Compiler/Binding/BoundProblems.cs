using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Nosfy's problems, each under its diagnostic's ID, and the ways the binders put them in a
    /// <see cref="Bound{T}"/>. A binder returns its problems with its value, and a
    /// value is there exactly when the binder could build one.
    /// </summary>
    internal static class BoundProblems
    {
        /// <summary>A semantic error (NOSFY003).</summary>
        public static Problem Error(TextSpan span, string message) =>
            new Problem(Stage.Semantic, span, message, true, NosfyDiagnostics.SemanticError.Id);

        /// <summary>Something the grammar allows but the compiler can't generate yet (NOSFY002).</summary>
        /// <param name="instead">What to write meanwhile, after the message; null for nothing.</param>
        public static Problem NotSupported(TextSpan span, string feature, string? instead = null) =>
            new Problem(Stage.Semantic, span, $"{feature} is not supported by this version of the rules compiler{(instead == null ? "" : "; " + instead)}", true, NosfyDiagnostics.NotSupported.Id);

        public static Problem Warning(Microsoft.CodeAnalysis.DiagnosticDescriptor descriptor, TextSpan span, string message) =>
            new Problem(Stage.Semantic, span, message, false, descriptor.Id);

        /// <summary>
        /// A line out of the grammar's order, or a rule, case or selector without what the
        /// grammar requires of it. The grammar gives these, so they are syntax errors (NOSFY001).
        /// </summary>
        public static Problem SyntaxError(TextSpan span, string message) =>
            new Problem(Stage.Syntax, span, message, true, NosfyDiagnostics.SyntaxError.Id);

        /// <summary>Whether any of the problems is a syntax error; a rule or case with one has failed.</summary>
        public static bool HasSyntaxErrors(this IEnumerable<Problem> problems) =>
            problems.Any(problem => problem.Stage == Stage.Syntax);

        /// <summary>Whether any of the problems is an error.</summary>
        public static bool HasErrors(this IEnumerable<Problem> problems) =>
            problems.Any(problem => problem.IsError);

        /// <summary>No value, because of <paramref name="problems"/>.</summary>
        public static Bound<T> Fail<T>(IEnumerable<Problem> problems)
            where T : notnull =>
            Bound<T>.Failed.With(problems);

        /// <summary>No value, because of <paramref name="problem"/>.</summary>
        public static Bound<T> Fail<T>(Problem problem)
            where T : notnull =>
            Bound<T>.Failed.With(problem);

        /// <summary>Whether a part that is there failed to bind: no value, and errors.</summary>
        public static bool IsFailed<T>(this Bound<T> bound)
            where T : notnull =>
            !bound.HasValue && bound.HasErrors;
    }
}
