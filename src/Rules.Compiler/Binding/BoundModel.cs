using System.Collections.Immutable;
using Microsoft.CodeAnalysis.Text;

// The checked form of a rule set: the features the compiler can generate code
// for, and what the example runner needs to check them. The binder produces it
// from the syntax tree; the emitter turns it into C#. Each union grows a case as
// the compiler learns a feature.

namespace Rules.Compiler.Binding
{
    /// <param name="Filters">Every filter, each after the filters it refers to.</param>
    public sealed record BoundRuleSet(
        string Namespace,
        string ClassName,
        ImmutableArray<BoundFilter> Filters,
        ImmutableArray<BoundRule> Rules,
        BoundExamples Examples);

    /// <summary>`filter Name`: a named condition that rules and other filters share.</summary>
    public sealed record BoundFilter(string Name, BoundPredicate Condition);

    /// <summary>How the examples compile. The emitter ignores it; the example runner uses it.</summary>
    /// <param name="Target">A member of <see cref="ExampleTargets.Supported"/>.</param>
    /// <param name="Preludes">In file order.</param>
    public sealed record BoundExamples(string Target, ImmutableArray<BoundPrelude> Preludes, ImmutableArray<BoundUsing> Usings);

    /// <param name="AssemblyName">Null for a prelude compiled into every example.</param>
    /// <param name="Code">The code block's content.</param>
    /// <param name="CodeSpan">The code block token's span in the rules file, fences included.</param>
    public sealed record BoundPrelude(string? AssemblyName, string Code, TextSpan CodeSpan);

    /// <param name="Alias">Null for a namespace import.</param>
    /// <param name="Name">The imported namespace, or the alias's namespace or type.</param>
    /// <param name="NameSpan">Where <paramref name="Name"/> is written in the rules file.</param>
    public sealed record BoundUsing(string? Alias, string Name, TextSpan NameSpan);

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

    /// <summary>
    /// A test over a symbol. Effect conditions test the referenced symbol, except under `in`,
    /// which tests the declarations around the reference. Filters and the operands of
    /// relations test a symbol on its own, so `in` there tests the declarations around it.
    /// </summary>
    public union BoundPredicate(
        BoundSymbolPredicate,
        BoundOrPredicate,
        BoundAndPredicate,
        BoundNotPredicate,
        BoundKeywordPredicate,
        BoundFilterPredicate,
        BoundRelationPredicate,
        BoundInPredicate);

    /// <summary>A name: a namespace, a type and the types deriving from it, or a member and its overrides.</summary>
    /// <param name="Reference">
    /// Dotted metadata-style name, e.g. "System.Collections.Generic.List`1", with any
    /// `using` alias already expanded.
    /// </param>
    /// <param name="Imports">
    /// Namespaces from `using` directives, searched in order when <paramref name="Reference"/>
    /// doesn't resolve as written. Empty when the reference starts with an alias.
    /// </param>
    /// <param name="Span">Where the reference is written in the rules file.</param>
    public sealed record BoundSymbolPredicate(string Reference, ImmutableArray<string> Imports, TextSpan Span);

    public sealed record BoundOrPredicate(ImmutableArray<BoundPredicate> Operands);

    public sealed record BoundAndPredicate(ImmutableArray<BoundPredicate> Operands);

    public sealed record BoundNotPredicate(BoundPredicate Operand);

    /// <summary>A symbol kind (`class`, `local function`), a bare modifier (`static`), `nested` or `any`.</summary>
    public sealed record BoundKeywordPredicate(string Keyword);

    /// <summary>A reference to a filter, by name.</summary>
    public sealed record BoundFilterPredicate(string Name);

    public enum BoundRelation
    {
        /// <summary>A strict base class matches the operand.</summary>
        Derives,

        /// <summary>An interface the type implements, directly or not, matches the operand.</summary>
        Implements,

        /// <summary>The return type, or the type of a property, field, parameter or local, matches the operand.</summary>
        Returns,
    }

    public sealed record BoundRelationPredicate(BoundRelation Relation, BoundPredicate Operand);

    /// <summary>`in P`: a declaration around the symbol or reference matches the operand.</summary>
    public sealed record BoundInPredicate(BoundPredicate Operand);
}
