using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Rules.Engine
{
    /// <summary>One rule of a rule set: its title and its checks.</summary>
    public sealed class RuleDefinition
    {
        /// <summary>A rule with one check.</summary>
        public RuleDefinition(DiagnosticDescriptor descriptor, string title, RuleEffect effect)
            : this(title, new RuleCase(descriptor, effect))
        {
        }

        /// <summary>
        /// A rule with several checks under one ID. For each occurrence, the first case that
        /// matches reports it, with that case's descriptor, so its message.
        /// </summary>
        public RuleDefinition(string title, params RuleCase[] cases)
        {
            Title = title;
            Cases = cases.ToImmutableArray();
        }

        public string Title { get; }

        /// <summary>In the order they are tried; at least one.</summary>
        public ImmutableArray<RuleCase> Cases { get; }
    }

    /// <summary>One check of a rule: what it reports with, and what it checks.</summary>
    public sealed class RuleCase
    {
        /// <param name="descriptor">The rule's ID, with this case's message.</param>
        public RuleCase(DiagnosticDescriptor descriptor, RuleEffect effect)
        {
            Descriptor = descriptor;
            Effect = effect;
        }

        public DiagnosticDescriptor Descriptor { get; }

        public RuleEffect Effect { get; }
    }

    /// <summary>What a rule checks. Mirrors the Effect production of grammar/rules.ebnf.</summary>
    public abstract class RuleEffect
    {
    }

    /// <summary>`forbid Target`: any reference to a matching symbol is a violation.</summary>
    public sealed class ForbidUse : RuleEffect
    {
        public ForbidUse(SymbolPredicate target) => Target = target;

        public SymbolPredicate Target { get; }
    }

    /// <summary>
    /// `forbid attribute T`: any attribute whose class is, or derives from, the attribute type
    /// <see cref="Attribute"/> names, on a declaration that matches <see cref="Declaration"/>.
    /// </summary>
    public sealed class ForbidAttribute : RuleEffect
    {
        /// <param name="declaration">Tests the declaration the attribute is attached to; its `in` starts at that declaration.</param>
        /// <param name="attribute">The attribute type's name, as for <see cref="SymbolPredicate.Attribute"/>.</param>
        public ForbidAttribute(SymbolPredicate declaration, string attribute, params string[] imports)
        {
            Declaration = declaration;
            Attribute = attribute;
            Imports = imports;
        }

        public SymbolPredicate Declaration { get; }

        public string Attribute { get; }

        public string[] Imports { get; }
    }
}
