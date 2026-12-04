using System.Collections.Immutable;

// The checked form of a rule set: only the features the compiler can generate
// code for. The binder produces it from the syntax tree; the emitter turns it
// into C#. Each union grows a case as the compiler learns a feature.

namespace Rules.Compiler.Binding
{
    public sealed record BoundRuleSet(string Namespace, string ClassName, ImmutableArray<BoundRule> Rules);

    /// <param name="Severity">A Microsoft.CodeAnalysis.DiagnosticSeverity member name.</param>
    /// <param name="MessageFormat">A string.Format pattern: {0} symbol, {1} target, {2} site, {3} rule.</param>
    public sealed record BoundRule(
        string Id,
        string Title,
        string Severity,
        string MessageFormat,
        string Category,
        string? Description,
        string? HelpLink,
        BoundEffect Effect);

    public union BoundEffect(BoundForbidUse);

    /// <summary>`forbid Target`.</summary>
    public sealed record BoundForbidUse(BoundPredicate Target);

    public union BoundPredicate(BoundSymbolPredicate, BoundOrPredicate, BoundAndPredicate, BoundNotPredicate);

    /// <param name="Reference">Dotted metadata-style name, e.g. "System.Collections.Generic.List`1".</param>
    public sealed record BoundSymbolPredicate(string Reference);

    public sealed record BoundOrPredicate(ImmutableArray<BoundPredicate> Operands);

    public sealed record BoundAndPredicate(ImmutableArray<BoundPredicate> Operands);

    public sealed record BoundNotPredicate(BoundPredicate Operand);
}
