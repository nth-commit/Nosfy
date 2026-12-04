using Microsoft.CodeAnalysis;

namespace Rules.Engine
{
    /// <summary>One rule of a rule set: its descriptor and its effect.</summary>
    public sealed class RuleDefinition
    {
        public RuleDefinition(DiagnosticDescriptor descriptor, string title, RuleEffect effect)
        {
            Descriptor = descriptor;
            Title = title;
            Effect = effect;
        }

        public DiagnosticDescriptor Descriptor { get; }

        public string Title { get; }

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
